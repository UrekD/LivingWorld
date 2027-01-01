using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Verse;
using Verse.AI;
using Verse.AI.Group;

namespace LivingWorld.Testing
{
    /// <summary>One process per seed. The census observes ordinary play, including the same colony after the day-30 reload.</summary>
    internal static class CourierChecks
    {
        private static int Now => Find.TickManager.TicksGame;
        private static string Seed => Environment.GetEnvironmentVariable("LIVINGWORLD_SEED") ?? "livingworld";
        private static void Report(string line) => Log.Message($"[LivingWorld:census] seed={Seed} tick={Now} {line}");

        private static Harmony observers;
        private static int injectedHourly, injectedAgain, injectedRaid, reloads, loss = -1, support;
        private static bool observing, bridgeHook;
        private static readonly HashSet<int> figures = new(), visits = new(), offers = new(), active = new(), asks = new();
        private static readonly HashSet<int> loose = new(), action = new(), peaceful = new(), overlap = new(), hostileOverlap = new();
        private static readonly HashSet<int> kin = new(), paid = new();
        private static readonly HashSet<(int id, string route, int trader, string result)> seen = new();
        private readonly record struct Raid(int Start, int Faction, int Map, int First);
        private static readonly HashSet<Raid> landed = new();
        private static readonly Dictionary<int, Raid> pending = new();

        internal static void Register()
        {
            if (AutoTest.Plan == "courier")
            {
                Fixtures();
                return;
            }

            observers = new Harmony(LivingWorldStartup.HarmonyId + ".couriercensus");
            foreach (string name in new[] { "Hourly", "FireAgain", "FireRaid" })
                observers.Patch(AccessTools.Method(typeof(BridgeChecks), name), prefix: new HarmonyMethod(typeof(CourierChecks), nameof(Injection)));
            foreach (Type type in new[] { typeof(RaidStrategyWorker), typeof(RaidStrategyWorker_PsychicRitualSiege), typeof(RaidStrategyWorker_SiegeMechanoid) })
                observers.Patch(AccessTools.DeclaredMethod(type, nameof(RaidStrategyWorker.MakeLords)), prefix: new HarmonyMethod(typeof(CourierChecks), nameof(RaidStarting)));
            observers.Patch(AccessTools.Method(typeof(GameEnder), nameof(GameEnder.CheckOrUpdateGameOver)), postfix: new HarmonyMethod(typeof(CourierChecks), nameof(GameOver)));
            observers.Patch(AccessTools.Method(typeof(Pawn), nameof(Pawn.SpawnSetup)), postfix: new HarmonyMethod(typeof(CourierChecks), nameof(Spawned)));
            observers.Patch(AccessTools.Method(typeof(WarDead), "Ask"), postfix: new HarmonyMethod(typeof(CourierChecks), nameof(Asked)));
            observers.Patch(AccessTools.Method(typeof(Bridge), nameof(Bridge.Notify_LordMade), new[] { typeof(Lord), typeof(Map), typeof(IEnumerable<Pawn>) }),
                postfix: new HarmonyMethod(typeof(CourierChecks), nameof(Arrived)));
            AutoTest.OnBegin.Add(() => Begin(false));
            AutoTest.Hourly.Add(Hourly);
            AutoTest.BeforeSave.Add(() =>
            {
                Sample();
                Report($"before-save {Counts()}");
                observing = WarDead.Armed = false;
            });
            AutoTest.AfterReload.Add(() => Begin(true));
            AutoTest.DailyMetrics.Add(Counts);
            AutoTest.Checks.Add(Results);
        }

        // The fixture plan is separate from the organic observers. Everything retained across a load is an ID or a value.
        private static readonly string[] phases = { "approach", "swap", "carry", "gathering", "kin-partial", "kin-stale", "paid-stale", "paid", "kin", "back", "local-drop", "disposal", "profit-delivered", "profit-unloaded", "old" };
        private static readonly string[] removals = { "approach", "carry", "loaded", "orphan", "drop", "no-home", "closing", "abandon", "attach" };
        private static readonly List<string> failures = new();
        private static readonly List<string> skips = new();
        private static int casesRan;
        private static bool chainDone, pendingSkip;
        internal static bool Failed => failures.Count > 0;
        private static string selector, phase, snapshot, lastStage;
        private static float rotStart, rotExpected;
        private static int rotTick;
        private static bool rotVerified, redirectedHome, loaded, started, booked, carried, departed, finished, captured, diverted, recaptured, faulted;
        private static int record, bodyId, pawnId, townId, traderId = -1, partyId = -1, fee, funds, requesterId, otherId, returned;
        private static readonly HashSet<int> letters = new();
        private static LivingWorldComponent Comp => LivingWorldComponent.Instance;
        private static Map Home => Neighbourhood.Home;
        private static WarDeadRecord Ask => Comp.warDead.Find(r => r.id == record);
        private static WorldParty Party => WorldParty.All.Find(p => p.ID == partyId);
        private static Settlement Town => LivingWorldComponent.WorldObjectById(townId) as Settlement;
        private static Pawn Trader => Home.mapPawns.AllPawnsSpawned.FirstOrDefault(p => p.thingIDNumber == traderId);
        private static Type Service => typeof(WarDead).Assembly.GetType("LivingWorld.Couriers");
        private static object Read(object o, string key) => o?.GetType().GetField(key, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)?.GetValue(o)
            ?? o?.GetType().GetProperty(key)?.GetValue(o);
        private static object Load => Read(Party, "courier");
        private static string Stage => Read(Load, "stage")?.ToString();
        private static ThingOwner Hold => (Load as IThingHolder)?.GetDirectlyHeldThings();
        private static bool IsKin => selector is "c02" or "c03" ||
            selector == "c08" && boundary < boundaries.Length && Boundary is "registration" or "kin-spawn" or "kin-lord" ||
            phase is "approach" or "kin" or "kin-partial" or "kin-stale" or "orphan" or "old";
        private static void Trace(string message) => Log.Message($"[LivingWorld:courier] {selector} tick={Now} {message}");
        private static void Require(bool ok, string why)
        {
            if (!ok) throw new InvalidOperationException(why);
        }
        // A world can lack a case's preconditions. Such a skip is reported loudly and the
        // chain moves on; the run fails only when every case skipped (end-of-run check).
        private sealed class FixtureSkip : Exception
        {
            public FixtureSkip(string why) : base(why) { }
        }
        private static void Guard(Action test)
        {
            try { test(); }
            catch (FixtureSkip e) { SkipCase(e.Message); }
            catch (Exception e)
            {
                failures.Add(selector + " " + e.GetBaseException().Message);
                Trace("FAIL " + e);
                StopObserving();
                if (fault != null) { fault.UnpatchAll(fault.Id); fault = null; }
                RestoreRelations();
                if (fallbackStaged) UnstageFallback();
            }
        }
        // A skip after MakeAsk must not leave its ask open: warDeadMaxOpen would turn the
        // next case's MakeAsk into a failure. Only an in-flight case owns its ask.
        private static void UndoPendingAsk()
        {
            if (finished || record <= 0) return;
            WarDeadRecord r = Comp.warDead.Find(a => a.id == record);
            if (r == null) return;
            Corpse body = WarDead.BodyOf(r);
            int figure = r.figureId;
            string label = "LW_WarDeadAskLabel".Translate(r.name.Named("NAME")).Resolve().CapitalizeFirst();
            // Couriers.Ended abandons a departed party; tear it down first so the skip
            // cannot leave a traveling party, its cargo or an outcome letter behind.
            WorldParty p = WorldParty.All.Find(w => w.ID == partyId);
            CourierLoad load = p is { Destroyed: false } && p.recordId == record ? p.courier : null;
            if (load is { Local: false } && load.Departed)
            {
                load.resultSent = true;
                Corpse cargo = Couriers.Cargo(load);
                if (cargo != null && !cargo.Destroyed) cargo.Destroy();
                WarDead.End(r, WarDeadEnd.Off);
                p.Disband();
                if (!p.Destroyed || WorldParty.All.Contains(p) || Couriers.Trips.Contains(p))
                    failures.Add(selector + " skipped trip survived its rollback");
                var outcomes = new HashSet<string> { "LW_Courier_LostLabel".Translate(load.name.Named("NAME")).Resolve(),
                    "LW_Courier_NoCreditLabel".Translate(load.name.Named("NAME")).Resolve() };
                if (Find.LetterStack.LettersListForReading.Concat(Queue).Any(l => outcomes.Contains(l.Label.Resolve())))
                    failures.Add(selector + " skipped trip left an outcome letter");
            }
            else WarDead.End(r, WarDeadEnd.Off);
            Comp.figures.RemoveAll(fig => fig.id == figure);
            Figures.ResetCache();
            foreach (Letter l in Find.LetterStack.LettersListForReading.Where(l => l.Label.Resolve() == label).ToList()) Find.LetterStack.RemoveLetter(l);
            Queue.RemoveAll(l => l.Label.Resolve() == label);
            if (body != null && !body.Destroyed && (body.Spawned || body.holdingOwner != null)) body.Destroy();
        }
        // The case order matches ContinueSuite's chain. Only the suite chains: a standalone
        // selector ends here, and the all-skipped check reports the outcome.
        private static void SkipCase(string why)
        {
            Trace($"SKIP case {selector}: {why}");
            skips.Add(selector + ": " + why);
            StopObserving();
            if (fault != null) { fault.UnpatchAll(fault.Id); fault = null; }
            UndoPendingAsk();
            RestoreRelations();
            if (fallbackStaged) UnstageFallback();
            string next = suite ? selector switch
            {
                "long" => "suite",
                "suite" => "c12",
                "c12" => "c03",
                "c03" => "c06",
                "c06" => "c08",
                "c08" => "c05",
                _ => null,
            } : null;
            if (next == null) { chainDone = true; finished = true; return; }
            selector = next;
            partyId = traderId = -1;
            record = 0;
            controlsDone = false;
            fee = 0;
            started = booked = carried = departed = finished = captured = diverted = recaptured = redirectedHome = faulted = false;
            lastStage = null;
            pendingSkip = true;
        }

        // A visual mismatch is safe to carry through the save. Report both sides of the reload.
        private static readonly List<string> iconProblems = new();

        private static void CheckIcon(WorldParty party, string path, string when)
        {
            var expected = PartyIconChecks.Expected(path);
            var icon = party.ExpandingIcon;
            var material = party.Material.mainTexture;
            string detail = $"{when} party={party.ID} expected={path} icon={icon?.name} material={material?.name}";
            Trace("icon " + detail);
            if (icon != expected || material != expected) iconProblems.Add($"{selector} {detail}");
        }

        private static void CheckTripIcon(string when)
        {
            WorldParty p = Party;
            if (p?.courier == null) return; // e.g. the trader swap before booking
            string stage = $"{when} {p.courier.stage}";
            if (IsKin) CheckIcon(p, "LivingWorld/World/KinCollection", stage);
            else if (p.courier.stage == TripStage.Homeward)
            {
                Require(p.courier.contents.Count == 0, "Homeward courier still has cargo");
                CheckIcon(p, "LivingWorld/World/Merchants", stage);
            }
            else CheckIcon(p, "LivingWorld/World/Courier", stage);
        }

        private static void Fixtures()
        {
            bool upset = GenCommandLine.TryGetCommandLineArg("livingworld-courier-upset", out string upsetArg);
            selector = GenCommandLine.TryGetCommandLineArg("livingworld-courier", out string arg) ? arg : upset ? "c04" : "suite";
            phase = selector?.Split(':').ElementAtOrDefault(1);
            lostStaged = GenCommandLine.TryGetCommandLineArg("livingworld-courier-lost", out _);
            toilStaged = GenCommandLine.TryGetCommandLineArg("livingworld-courier-toil", out string toilArg);
            toilMoment = toilStaged ? toilArg is "walk" or "carry" ? toilArg : "gathering" : null;
            reloadStaged = GenCommandLine.TryGetCommandLineArg("livingworld-courier-reload", out string reloadArg);
            reloadMoment = reloadStaged ? reloadArg is "walk" or "carry" or "reissue" ? reloadArg : null : null;
            if (reloadStaged && reloadMoment == null) failures.Add("unknown courier reload moment " + reloadArg);
            upsetMoment = upset && upsetArg is "walk" or "carry" or "gathering" or "collector" or "killed" or "downed" or "lost-collector" ? upsetArg : null;
            if (upset && (upsetMoment == null || selector != "c04")) failures.Add($"unknown courier upset moment {upsetArg} for {selector}");
            if (!(selector == "suite" || Enumerable.Range(1, 8).Any(i => selector == $"c{i:00}") || selector == "c11" || selector == "c12"
                || phases.Any(p => selector == "c09:" + p) || removals.Any(p => selector == "c10:" + p)))
                failures.Add("unknown courier selector " + selector);
            suite = selector == "suite";
            if (suite) selector = "long";
            AutoTest.Hourly.Add(Hourly);
            AutoTest.Hourly.Add(() => AutoTest.TendColonists(Find.AnyPlayerHomeMap));
            AutoTest.Checks.Add(() => iconProblems);
            AutoTest.OnBegin.Add(() => Guard(() =>
            {
                var tribute = new WorldParty { def = LWPartyDefOf.LW_Party, kind = LWPartyDefOf.LW_Tribute };
                CheckIcon(tribute, "LivingWorld/World/Tribute", "tribute");
                if (phase != "old") return;
                Require(AutoTest.LoadSaveName != null && Comp.warDead.Count >= 3 && WorldParty.All.All(p => Read(p, "courier") == null), "missing legacy fixture");
                Require(Comp.warDead.Count(r => WarDead.CarriedBy(r) != null) >= 2 && Comp.warDead.Any(r => WarDead.BodyOf(r)?.timeOfDeath != r.diedTick && WarDead.CarriedBy(r) != null),
                    "legacy caravan and aged body");
                Require(Comp.warDead.Any(r => r.asked && WarDead.BodyOf(r)?.Spawned == true), "legacy map ask");
            }));
            AutoTest.BeforeSave.Add(() => Guard(() =>
            {
                try { Unblock(); } finally { Purge(); }
                if (failures.Count != 0) return;
                if (!(pendingSkip || chainDone)) Require(started && ReadyForSave(), "missed phase " + phase + " at " + Stage);
                if (phase == "orphan")
                {
                    var lord = Home.lordManager.lords.Single(l => l.loadID == (int)Read(Load,"lordId"));
                    AccessTools.Field(lord.LordJob.GetType(),"partyId").SetValue(lord.LordJob,-1);
                    Require((int)Read(lord.LordJob,"partyId") < 0, "orphan setup");
                }
                CheckTripIcon("save");
                snapshot = Snapshot();
                Trace("save " + snapshot);
            }));
            AutoTest.AfterReload.Add(() => Guard(() =>
            {
                loaded = true;
                if (failures.Count != 0) return;
                Trace("reload " + Snapshot());
                if (reloadStaged) Trace("reloaded at the " + reloadMoment + " moment; the trip must depart");
                Require(snapshot == Snapshot(), "custody or progress changed across reload");
                CheckTripIcon("reload");
                returned = WarDead.StatReturned;
                if (pendingSkip || chainDone) return; // no case in flight across the reload
                if (selector is "c07" or "suite")
                {
                    if (suite) { CheckLongTrip(); ReservedTrader(); }
                if (longParty <= 0) Trace("suite reload controls skipped: the long trip never ran");
                    Require(diverted && Party.destinationId != townId && WarDead.AcceptsAt(Ask, Party.Destination as Settlement), "capture did not divert");
                    Settlement fallback = (Settlement)Party.Destination;
                    Town.SetFaction(Comp.FactionById(requesterId));
                    Require(WarDead.AcceptsAt(Ask, Town) && !WarDead.AcceptsAt(Ask, fallback), "recaptured town is sole recipient");
                    Require(!((List<int>)Read(Load,"failedTownIds")).Contains(townId), "stale failed route after conquest");
                    recaptured = true;
                }
                if (phase is "profit-delivered" or "profit-unloaded")
                {
                    Require(Stage == "Homeward" && !(bool)Read(Load,"profitSettled"),"premature profit");
                    Party.Origin.SetFaction(Comp.FactionById(requesterId));
                    ObservePayout();
                }
                if (phase is "kin-stale" or "paid-stale")
                {
                    var c = Party.courier;
                    Require(c.exited.Count > 0 && c.exited.Count < c.roster.Count && !c.debitAttempted, "missing split");
                    Pawn first = Find.WorldPawns.AllPawnsAlive.First(a => c.exited.Contains(a.thingIDNumber) && a.thingIDNumber != c.traderId);
                    Require(first.Faction == Party.Faction && first.thingIDNumber != c.traderId, "SKIP no exited escort");
                    Require(Couriers.Reserved(first) && Figures.ShouldKeep(first), "split member eligible for world pawn collection");
                    first.SetFaction(Comp.FactionById(IsKin ? otherId : requesterId));
                    faulted = first.Faction != Party.Faction;
                    Trace("reassigned exited member " + first.thingIDNumber);
                }
                if (selector.StartsWith("c10:")) Removal();
            }));
            AutoTest.Checks.Add(() =>
            {
                try { Unblock(); } finally { StopObserving(); }
                if (failures.Count == 0)
                {
                    if (casesRan == 0 && skips.Count != 0) failures.Add($"all {skips.Count} courier cases skipped: {string.Join("; ", skips)}");
                    else if (skips.Count != 0) Trace("skip summary " + string.Join("; ", skips));
                    if (!chainDone && (!finished || !loaded)) failures.Add($"{selector} incomplete stage={Stage} carry={carried} departed={departed}");
                }
                return failures;
            });
        }

        private static List<Letter> Queue => Traverse.Create(Find.LetterStack).Field("letterQueue").GetValue<List<Letter>>();
        private static void Purge()
        {
            if (!started) return;
            foreach (Letter l in Find.LetterStack.LettersListForReading.Where(l => !letters.Contains(l.ID)).ToList()) Find.LetterStack.RemoveLetter(l);
            Queue.RemoveAll(l => !letters.Contains(l.ID));
            foreach (Letter l in Find.Archive.ArchivablesListForReading.OfType<Letter>().Where(l => !letters.Contains(l.ID)).ToList()) Find.Archive.Remove(l);
        }

        private static string Snapshot()
        {
            object load = Load;
            string state = string.Join("/", new[] { "stage", "mode", "corpseId", "pawnId", "diedTick", "jobId", "companionJobId", "lordId", "collectorId",
                "companionId", "fee", "paid", "debitAttempted", "cleanup", "reasonKey", "resultSent", "profitSettled", "creditClosed", "exitedFreeKg" }.Select(k => Read(load, k)));
            string Ids(string key) => string.Join(",", Read(load, key) as List<int> ?? new());
            Corpse body = WarDead.BodyOf(Ask) ?? Hold?.FirstOrDefault() as Corpse;
            return $"party={Party?.ID} tile={Party?.Tile} dest={Party?.destinationId} left={Read(Party,"costLeft")} state={state} roster={Ids("roster")} exited={Ids("exited")} body={body?.thingIDNumber}/{body?.InnerPawn?.thingIDNumber}/{body?.ParentHolder?.GetType().Name} silver={Demands.ColonySilver(Home)}";
        }

        private static bool ReadyForSave() => selector switch
        {
            "c07" => diverted,
            "c08" => boundary == 0 && faulted && Stage == "Stopping" && Hold.Count == 1 && Hold[0] == WarDead.BodyOf(Ask),
            "suite" => diverted && departed && Stage == "Delivering",
            "long" => !reloadStaged || ReloadMomentReached(),
            _ => phase switch
            {
                "approach" => Stage == "Approaching",
                "swap" => !booked && Trader != null && Figures.Of(Trader)?.visits >= 2,
                "carry" or "orphan" => WarDead.BodyOf(Ask)?.ParentHolder is Pawn_CarryTracker,
                "attach" or "closing" or "abandon" => faulted && Stage == "Stopping" && Hold.Count == 1,
                "paid-stale" => Stage == "Gathering" && Party.courier.exited.Count > 1 && Party.courier.exited.Count < Party.courier.roster.Count,
                "gathering" or "kin-partial" or "kin-stale" => Stage == "Gathering" && ((List<int>)Read(Load,"exited")).Count < ((List<int>)Read(Load,"roster")).Count,
                "paid" or "kin" or "loaded" => departed && Stage == "Delivering" && MidEdge(),
                "drop" or "no-home" or "old" => departed && Stage == "Delivering",
                "back" => Stage == "BringingBack" && MidEdge(),
                "disposal" or "local-drop" => faulted && Stage == "Stopping" && Ask == null && Hold.Count == 1,
                "profit-delivered" or "profit-unloaded" => Stage == "Homeward",
                _ => true
            }
        };

        // The save round-trip check saves once at each staged pickup moment of the long trip.
        private static bool ReloadMomentReached() => reloadMoment switch
        {
            "walk" => booked && Stage == "Collecting" && WarDead.BodyOf(Ask)?.Spawned == true,
            "carry" => Stage == "Collecting" && WarDead.BodyOf(Ask)?.ParentHolder is Pawn_CarryTracker,
            _ => booked && reissueSwitched && (int)Read(Load, "jobId") != bookedJobId,
        };

        // Regression keeps one longer paid trip in flight across the other fixtures. Individual
        // selectors expand the boundary checks in their own processes without sharing a colony.
        private static bool suite;
        private static int longParty = -1, longRecord, longBody, longPawn, longTrader, suiteTown = -1, suiteSource = -1;
        private static void CheckLongTrip()
        {
            if (longParty <= 0) return; // worlds without the long trip keep nothing in flight
            WorldParty p = WorldParty.All.Single(v => v.ID == longParty);
            object c = Read(p,"courier");
            var hold = ((IThingHolder)c).GetDirectlyHeldThings();
            Require(Read(c,"stage").ToString() == "Delivering" && Read(c,"paid") is true && p.recordId == longRecord &&
                hold.Count == 1 && hold[0] is Corpse b && b.thingIDNumber == longBody && b.InnerPawn.thingIDNumber == longPawn &&
                b.holdingOwner == hold && WarDead.BodyOf(Comp.warDead.Single(r => r.id == longRecord)) == b, $"long trip lost custody: stage={Read(c,"stage")} paid={Read(c,"paid")} held={hold.Count} record={p.recordId}/{longRecord} at {p.Tile} bound for {p.destinationId}");
        }

        private static void ContinueSuite()
        {
            if (selector == "long" && departed)
            {
                (longParty,longRecord,longBody,longPawn,longTrader) = (partyId,record,bodyId,pawnId,traderId);
                casesRan++;
                finished = true;
                // The reload knob consumes the process's one save round-trip; chaining on would
                // deny the next fixture its own reload and its capture checks.
                if (reloadStaged) return;
            }
            if (!finished) return;
            CheckLongTrip();
            RestoreRelations();
            if (selector == "c05")
            {
                if (longParty <= 0) throw new FixtureSkip("long trip did not run; c05 reuses its party");
                (partyId,record,bodyId,pawnId) = (longParty,longRecord,longBody,longPawn);
                Trace("c10:loaded second booking " + Snapshot());
                Removal();
                return;
            }
            selector = selector switch
            {
                "long" => "suite", // c01, c04, c07, c09:paid and c11 read controls
                "suite" => "c12",
                "c12" => "c03", // the kin booking also exercises c02
                "c03" => "c06",
                "c06" => "c08",
                "c08" => "c05",
                _ => throw new InvalidOperationException("unexpected suite fixture")
            };
            partyId = traderId = -1;
            record = 0;
            controlsDone = false;
            fee = 0;
            started = booked = carried = departed = finished = captured = diverted = recaptured = redirectedHome = faulted = false;
            lastStage = null;
            Trace("starting next case");
        }

        // The checks compare silver, custody and relations over three days. A war between the carrier and the kin rightly brings a body back,
        // and a plundered town rightly costs its people silver, so the world makes no wars, founds no towns and keeps its bands at home meanwhile.
        private static bool quiet;
        private static void QuietWorld()
        {
            if (quiet) return;
            quiet = true;
            LivingWorldSettings s = LivingWorldMod.Stored;
            s.simulateDiplomacy = s.simulateWarfare = s.allowConquest = s.allowExpansion = false; // bandit camps stay on: c05 pitches one
            foreach (WorldParty p in WorldParty.All.ToList())
                if (RaidBands.Is(p.kind) && p.phase == PartyPhase.Outbound && !Camps.IsCamp(p)) p.TurnBack();
        }

        // Observe the exact tick between two exits. A phase is never inferred from elapsed time.
        internal static bool Step(int elapsed)
        {
            QuietWorld();
            if (!finished && failures.Count == 0 && elapsed >= 2500)
                Guard(() =>
                {
                    if (!started)
                    {
                        if (suite && Home.lordManager.lords.Any(l => l.LordJob is LordJob_TradeWithColony && l.faction.loadID == otherId)) return;
                        if (selector == "c12") StageFallback();
                        StartFixture();
                    }
                    if (!finished && (phase != "swap" || loaded)) Advance();
                    if (suite) ContinueSuite();
                });
            return failures.Count == 0 && !loaded && (phase != null || selector is "suite" or "c07" or "c08" || reloadStaged) && started && ReadyForSave();
        }

        private static Settlement Nearby(Faction f)
        {
            var around = new List<PlanetTile>();
            Home.Tile.Layer.GetTileNeighbors(Home.Tile.tileId, around);
            foreach (PlanetTile t in around)
                if (!Find.WorldObjects.AnyWorldObjectAt(t) && Find.WorldReachability.CanReach(Home.Tile, t) && Leg(Home.Tile, t, out _, out _))
                    return SettlementOps.Found(f, t, 300f);
            throw new FixtureSkip("no adjacent free settlement site");
        }

        private static Settlement RoadTown(Faction f)
        {
            var queue = new Queue<PlanetTile>();
            var seenTiles = new HashSet<PlanetTile> { Home.Tile };
            var neighbours = new List<PlanetTile>();
            queue.Enqueue(Home.Tile);
            while (queue.TryDequeue(out var tile) && seenTiles.Count < 250)
            {
                if (tile != Home.Tile && !Find.WorldGrid.IsNeighbor(tile,Home.Tile) && !Find.WorldObjects.AnyWorldObjectAt(tile)
                    && Leg(Home.Tile,tile,out int n,out int ticks) && n >= 3 && ticks < 75000)
                {
                    WorldPath path = tile.Layer.Pather.FindPath(Home.Tile,tile,null);
                    try
                    {
                        if (path.NodesReversed.Skip(1).SkipLast(1).All(t => Camps.TileOk(t))) return SettlementOps.Found(f,tile,300f);
                    }
                    finally { path.ReleaseToPool(); }
                }
                neighbours.Clear();
                tile.Layer.GetTileNeighbors(tile.tileId,neighbours);
                foreach (var t in neighbours)
                    if (seenTiles.Add(t) && !Find.World.Impassable(t)) queue.Enqueue(t);
            }
            throw new FixtureSkip("no path of 3+ edges with camp-ok tiles");
        }

        private static int roadSaveTick, minTravel;
        private static bool MidEdge()
        {
            if (Party == null || Party.Tile == Home.Tile || Party.NeedsPathForTest || Couriers.Cargo(Party.courier) != WarDead.BodyOf(Ask)) return false;
            float left = (float)Read(Party,"costLeft"), total = (float)Read(Party,"costTotal");
            if (left < 250 || left > total - 200 || !Leg(Party.Tile,Party.GoalTile,out _,out int ticks)) return false;
            minTravel = (int)(ticks - total + left);
            roadSaveTick = Now;
            return true;
        }

        private static void StartFixture()
        {
            started = true;
            pendingSkip = false;
            fallbackRequester = 0;
            attemptStart = Now;
            if (!suite || selector == "long") letters.UnionWith(Find.Archive.ArchivablesListForReading.OfType<Letter>().Concat(Find.LetterStack.LettersListForReading).Concat(Queue).Select(l => l.ID));
            var factions = Candidates();
            Trace("candidates " + string.Join(", ",factions.Select(f => $"{f.def.defName} basic={f.def.basicMemberKind?.defName ?? "none"} town={f.def.pawnGroupMakers?.FirstOrDefault(m => m.kindDef == PawnGroupKindDefOf.Settlement)?.options?.FirstOrDefault()?.kind?.defName}")));
            Faction carrier = PickCarrier(factions);
            Faction requester = PickRequester(factions, carrier);
            if (phase == "old")
            {
                record = Comp.warDead.First(r => r.asked && WarDead.BodyOf(r)?.Spawned == true).id;
                requester = Comp.FactionById(Ask.factionId);
                Require(Peace(requester,Faction.OfPlayer) && WarDead.BodyOf(Ask).timeOfDeath == Ask.diedTick, "legacy identity");
                // The old d16 home is 209 edges away. Simulate capture only after proving the
                // original request loaded unchanged, then let its own people collect nearby.
                Settlement oldHome = Find.WorldObjects.Settlements.Single(s => s.ID == Ask.homeId);
                Require(WarDead.AcceptsAt(Ask,oldHome), "legacy original town");
                oldHome.SetFaction(factions.First(f => f != requester));
                townId = Nearby(requester).ID;
                Require(WarDead.AcceptsAt(Ask,Town), "new legacy fallback town");
            }
            else
            {
                if (!Peace(requester, Faction.OfPlayer))
                {
                    fallbackRequester = requester.loadID;
                    Neutralize(requester, Faction.OfPlayer);
                }
                if (selector == "c12")
                    throw new FixtureSkip(fallbackRequester > 0 ? "fallback requester exercised; the exit must restore it"
                        : "no fallback requester materialized; the staging still restores");
                if (selector == "long")
                {
                    var far = Find.WorldObjects.Settlements.Where(t => t.Spawned && t.Faction == requester && t.Tile.Layer == Home.Tile.Layer)
                        .OrderBy(t => Find.WorldGrid.ApproxDistanceInTiles(t.Tile,Home.Tile))
                        .FirstOrDefault(t => Leg(Home.Tile,t.Tile,out _,out int duration) && duration > 200000 && duration < 800000);
                    if (far == null) throw new FixtureSkip("no requester settlement 200k-800k travel ticks away");
                    townId = far.ID;
                }
                else if (selector == "c05" || phase is "back" or "profit-unloaded" or "disposal" or "paid" or "kin" or "loaded")
                    townId = RoadTown(requester).ID;
                else
                {
                    // The cases share one town only while it is the requester's: after a war another people asks, and a hostile town may not collect.
                    if (!suite || (LivingWorldComponent.WorldObjectById(suiteTown) as Settlement)?.Faction != requester) suiteTown = Nearby(requester).ID;
                    townId = suiteTown;
                }
                if (selector is "c07" or "suite") Nearby(requester);
                record = MakeAsk(Town).id;
            }
            requesterId = requester.loadID;
            otherId = carrier.loadID;
            if (selector is "c04" or "suite") ReturnControls();
            if (selector is "c11" or "suite") TransitControls();
            Corpse body = WarDead.BodyOf(Ask);
            bodyId = body.thingIDNumber;
            pawnId = body.InnerPawn.thingIDNumber;
            body.SetForbidden(false, false);
            string bodyProblem = LocalProblem(Ask,body,Home);
            if (!Ask.asked || bodyProblem != null) throw new FixtureSkip("invalid body " + bodyProblem);
            bool hasPath = Leg(Home.Tile,Town.Tile,out int edges,out int ticks) && Leg(Town.Tile,Home.Tile,out _,out int approach) && ticks + approach < Ask.deadlineTick - Now;
            if (!hasPath) throw new FixtureSkip("no path within the deadline");
            Trace($"ask={record} corpse={bodyId} pawn={pawnId} home={townId} edges={edges} ticks={ticks} peace={Peace(requester,Faction.OfPlayer)}");
            if (IsKin && !HasMember(requester)) throw new FixtureSkip("no humanlike member");
            if (!IsKin)
            {
                if (suiteSource < 0) suiteSource = Nearby(carrier).ID;
                foreach (int stack in selector == "long" ? Enumerable.Repeat(450,12) : new[] { 22, 400 })
                {
                    Thing silver = ThingMaker.MakeThing(ThingDefOf.Silver);
                    silver.stackCount = stack;
                    GenSpawn.Spawn(silver, CellFinder.RandomClosewalkCellNear(body.Position,Home,5),Home);
                    silver.SetForbidden(false,false);
                }
                Pawn trader = Visit(carrier,body);
                if (phase == "swap")
                {
                    int original = trader.thingIDNumber;
                    foreach (Pawn p in trader.GetLord().ownedPawns.ToArray()) p.ExitMap(false, Rot4.North);
                    trader = Visit(carrier,body);
                    Require(trader.thingIDNumber == original && Figures.Of(trader)?.visits >= 2, "SKIP trader swap");
                }
                if (selector is "c01" or "suite")
                {
                    Lord trade = trader.GetLord();
                    int delta = trade.ownedPawns.Sum(Bridge.SilverOf) - Bridge.ContextOf(trade).silverAtStart;
                    Thing coins = ThingMaker.MakeThing(ThingDefOf.Silver);
                    coins.stackCount = Profit - delta;
                    Require(coins.stackCount > 0 && coins.stackCount <= coins.def.stackLimit && trader.inventory.innerContainer.TryAdd(coins,false), "SKIP sale proceeds");
                }
                traderId = trader.thingIDNumber;
                Require(traderId != longTrader, "reserved trader returned to the colony");
            }
            returned = WarDead.StatReturned;
        }

        // Settlement controls start with a real ask and a registered loaded party. Job and road
        // tests independently check how the party gets here. No fabricated quest or test Def.
        private static WorldParty LoadedParty(WarDeadRecord r, ReturnMode mode)
        {
            bool kin = mode == ReturnMode.Kin;
            Settlement origin = kin ? Town : Bridge.NearestSettlement(Comp.FactionById(otherId),Home.Tile);
            Corpse body = WarDead.BodyOf(r);
            body.DeSpawn();
            return WorldParty.Launch(kin ? LWPartyDefOf.LW_KinCollection : LWPartyDefOf.LW_Merchants,origin.Faction,origin,Town,null,p =>
            {
                p.Tile = Home.Tile;
                p.recordId = r.id;
                p.courier = new CourierLoad(p)
                {
                    mode = mode, stage = TripStage.Delivering, paid = !kin, fee = kin ? 0 : 55, lordEnded = true,
                    mapId = Home.uniqueID, mapParentId = Home.Parent.ID, homeTile = Home.Tile, mapName = Home.Parent.Label,
                    carrierFactionId = origin.Faction.loadID, carrierName = origin.Faction.Name, corpseId = r.corpseId,
                    pawnId = r.pawn.thingIDNumber, diedTick = r.diedTick, deadlineTick = r.deadlineTick,
                    originalHomeId = r.homeId, townId = Town.ID, townName = Town.Label, requesterId = r.factionId,
                    requesterName = Town.Faction.Name, name = r.name
                };
                Require(p.courier.contents.TryAdd(body,false), "fixture hold");
            });
        }

        private static void ReturnControls()
        {
            var f = Town.Faction;
            var state = Comp.ExistingStateFor(f);
            var life = Town.GetComponent<CompSettlementLife>();
            Require(f.HasGoodwill && state != null && life.initialized, "SKIP no goodwill or town");
            var player = Faction.OfPlayer;
            var a = f.RelationWith(player);
            var b = player.RelationWith(f);
            var saved = (a.kind,b.kind,a.baseGoodwill,b.baseGoodwill,life.fame,state.grievances);
            try
            {
                foreach (ReturnMode mode in new[] { ReturnMode.Personal, ReturnMode.Kin, ReturnMode.Courier })
                {
                    a.kind = b.kind = FactionRelationKind.Neutral;
                    a.baseGoodwill = b.baseGoodwill = 0;
                    life.fame = 0;
                    var r = MakeAsk(Town,true);
                    Corpse body = WarDead.BodyOf(r);
                    Require(!r.byColony && r.eases && f.PlayerGoodwill == 0 && WarDead.AcceptsAt(r,Town), "SKIP outside attribution");
                    (life.sickKind, life.sickSince) = (SickKind.Plague, SimClock.Now - 3 * GenDate.TicksPerDay);
                    try { Require(!WarDead.AcceptsAt(r,Town) && WarDead.Validate(r) == null, "closed gates accepted a body or ended the request"); }
                    finally { Sickness.Clear(life); }
                    state.grievances = new() { new Grievance { otherFactionId = player.loadID, amount = 40 } };
                    int count = Receipts, stat = WarDead.StatReturned, before = Comp.deeds.Count;
                    int gain = mode == ReturnMode.Personal ? 10 : mode == ReturnMode.Kin ? 7 : 4;
                    // A positive change drifts toward natural goodwill; mirror the engine adjustment the commit gets.
                    int expected = f.CalculateAdjustedGoodwillChange(Faction.OfPlayer, gain);
                    var matching = new PendingRevenge { factionId = r.factionId, causeId = Comp.NextId() };
                    var unrelated = new PendingRevenge { factionId = r.factionId, causeId = Comp.NextId() };
                    r.vendettaCause = matching.causeId;
                    Comp.revenge.Add(matching);
                    Comp.revenge.Add(unrelated);
                    var witness = PawnGenerator.GeneratePawn(new PawnGenerationRequest(r.pawn.kindDef,f,forceGenerateNewPawn:true,canGeneratePawnRelations:false));
                    Find.WorldPawns.PassToWorld(witness);
                    var avenger = new Figure { id = Comp.NextId(), pawn = witness, role = FigureRole.Warlord, factionId = f.loadID, homeId = Town.ID,
                        name = witness.LabelShort, avenges = r.name, heirOfFallen = mode == ReturnMode.Kin, nemesis = Home.mapPawns.FreeColonistsSpawned.First() };
                    Comp.figures.Add(avenger);
                    try
                    {
                        if (mode == ReturnMode.Personal)
                        {
                            Caravan car = CommissionChecks.TownCaravan(Town);
                            try
                            {
                                body.DeSpawn();
                                CaravanInventoryUtility.GiveThing(car,body);
                                Require(WarDead.Return(r.id,car,Town) && !WarDead.Return(r.id,car,Town), "personal commit");
                            }
                            finally { RoadChecks.DisposeCaravan(car); }
                        }
                        else
                        {
                            r.deadlineTick = Now;
                            WorldParty p = LoadedParty(r,mode);
                            Require(!Camps.IsVictim(p,p.Faction) && (mode != ReturnMode.Kin || !Camps.IsVictim(p,null)), "kin camp risk");
                            p.Tile = Town.Tile;
                            var all = Find.FactionManager.AllFactionsListForReading;
                            var carrier = p.Faction;
                            int index = all.IndexOf(carrier), n = all.Count;
                            Require(Couriers.Eligible(p,out _,out _,out _), "ineligible before replacement");
                            try
                            {
                                all[index] = player;
                                Require(all.Count == n && !all.Contains(carrier) && !Couriers.Eligible(p,out _,out _,out _), "replaced carrier eligible");
                            }
                            finally { all[index] = carrier; }
                            Couriers.Arrive(p);
                            Require(p.courier.resultSent && !WarDead.Deliver(p), "inclusive deadline or duplicate delivery");
                            p.Disband();
                        }
                        float grudge = Diplomacy.GrudgeAgainst(state,player);
                        Trace($"outside {mode} goodwill={f.PlayerGoodwill} expected={expected} natural={f.NaturalGoodwill} fame={life.fame} grudge={grudge} feud={WarDead.LastFeudRest}");
                        Require(body.Destroyed && !Comp.warDead.Contains(r) && f.PlayerGoodwill == expected && Math.Abs(life.fame - gain * .02f) < .0001f &&
                            grudge == 25 && Receipts == count + 1 && WarDead.StatReturned == stat + 1 && Comp.deeds.Count == before + (mode == ReturnMode.Personal ? 1 : 0),
                            "outside credit " + mode);
                        Require(!Comp.revenge.Contains(matching) && Comp.revenge.Contains(unrelated) && (avenger.heirOfFallen ?
                            !avenger.FeudOpen && WarDead.LastFeudRest == FeudRest.Ended : avenger.FeudOpen && avenger.feudReturns == Feuds.MaxReturns &&
                            WarDead.LastFeudRest == FeudRest.Softened), "feud or vendetta " + mode);
                    }
                    finally
                    {
                        Comp.revenge.Remove(matching);
                        Comp.revenge.Remove(unrelated);
                        Comp.figures.Remove(avenger);
                        Figures.ResetCache();
                    }
                }
            }
            finally { (a.kind,b.kind,a.baseGoodwill,b.baseGoodwill,life.fame,state.grievances) = saved; }
        }

        private static void TransitControls()
        {
            Faction f = Town.Faction;
            var relation = f.RelationWith(Faction.OfPlayer);
            var settings = LivingWorldMod.Stored;
            var trade = Town.GetComponent<TradeRequestComp>();
            var was = (trade.requestThingDef,trade.requestCount,trade.expiration);
            int filled = TradeRequests.StatFulfilled;
            try
            {
                trade.requestThingDef = ThingDefOf.Steel;
                trade.requestCount = 8;
                trade.expiration = Now + 500;
                Require(trade.ActiveRequest && TradeRequests.Active, "SKIP inactive vanilla trade control");
                foreach (string change in new[] { "Late","Relations","warDead","figures","worldParties" })
                {
                    var r = MakeAsk(Town);
                    if (change == "Late") r.deadlineTick = Now-1;
                    WorldParty p = LoadedParty(r,ReturnMode.Courier);
                    var c = p.courier;
                    Corpse cargo = Couriers.Cargo(c);
                    int n = Receipts, stat = WarDead.StatReturned;
                    float fame = Town.GetComponent<CompSettlementLife>().fame;
                    var prior = (relation.kind,settings.warDead,settings.figures,settings.worldParties);
                    try
                    {
                        Require(cargo != null && p.Tile != Town.Tile && !c.creditClosed && !p.CanTradeNow && Peace(f,Faction.OfPlayer), "SKIP road setup");
                        if (change == "Relations") relation.kind = FactionRelationKind.Hostile;
                        if (change == "warDead") settings.warDead = false;
                        if (change == "figures") settings.figures = false;
                        if (change == "worldParties") settings.worldParties = false;
                        Require(Couriers.BeforeMove(p) && c.creditClosed == (change != "worldParties"), "credit latch " + change);
                    }
                    finally { (relation.kind,settings.warDead,settings.figures,settings.worldParties) = prior; }
                    p.Tile = Town.Tile;
                    Couriers.Arrive(p);
                    int credit = change == "worldParties" ? 1 : 0;
                    Require(c.resultSent && cargo.Destroyed && !Comp.warDead.Contains(r) && Receipts == n + credit && WarDead.StatReturned == stat + credit &&
                        trade.ActiveRequest && filled == TradeRequests.StatFulfilled && !WarDead.Deliver(p), "handover " + change);
                    if (credit == 0)
                    {
                        string why = Couriers.Text(change is "Late" or "Relations" ? change : "Closed");
                        Require(fame == Town.GetComponent<CompSettlementLife>().fame && Find.LetterStack.LettersListForReading.Concat(Queue).OfType<ChoiceLetter>()
                            .Count(l => l.Text.ToString().Contains(r.name) && l.Text.ToString().Contains(why)) == 1, "wrong uncredited letter " + change);
                    }
                    Trace($"handover {change} credit={credit} active vanilla request untouched");
                    p.Disband();
                }
                Caravan car = CommissionChecks.TownCaravan(Town,(ThingDefOf.Steel,8));
                try
                {
                    Require(!trade.GetCaravanGizmos(car).OfType<Command_Action>().Any(g => g.defaultLabel == Couriers.Text("Hire")) &&
                        Handover.Count(car,ThingDefOf.Steel) == 8, "vanilla goods setup");
                    TradeRequests.FulfillMethod.Invoke(trade,new object[] { car });
                    Require(!trade.ActiveRequest && TradeRequests.StatFulfilled == filled + 1 && Handover.Count(car,ThingDefOf.Steel) == 0, "vanilla receipt");
                }
                finally { RoadChecks.DisposeCaravan(car); }
            }
            finally { (trade.requestThingDef,trade.requestCount,trade.expiration) = was; }
        }

        internal static WarDeadRecord MakeAsk(Settlement town, bool outside = false)
        {
            // Spawning another item in a full cell can displace an earlier booked body. Checked before
            // generating, so a crowded map skips without leaving a figure behind.
            if (!CellFinder.TryRandomClosewalkCellNear(Home.mapPawns.FreeColonistsSpawned.First().Position,Home,4,
                out IntVec3 cell, x => x.GetFirstItem(Home) == null))
                throw new FixtureSkip("no free pickup cell");
            Pawn p = PawnGenerator.GeneratePawn(new PawnGenerationRequest(town.Faction.def.basicMemberKind ?? town.Faction.RandomPawnKind(), town.Faction, PawnGenerationContext.NonPlayer,
                forceGenerateNewPawn: true, canGeneratePawnRelations: false));
            var fig = new Figure { id = Comp.NextId(), pawn = p, name = p.Name.ToStringFull, role = FigureRole.Traveller, status = FigureStatus.Active,
                sinceTicks = SimClock.Now, factionId = town.Faction.loadID, homeId = town.ID, homeName = town.Label };
            Comp.figures.Add(fig);
            Figures.ResetCache();
            GenSpawn.Spawn(p,cell,Home);
            bool armed = WarDead.Armed;
            try
            {
                WarDead.Armed = true;
                Map map = p.Map;
                try
                {
                    if (outside) map.Parent.SetFaction(null);
                    Require(!outside || !map.IsPlayerHome, "SKIP non-home death");
                    p.Kill(null);
                }
                finally { if (outside) map.Parent.SetFaction(Faction.OfPlayer); }
                WarDead.DailyCheck(Comp);
                Require(WarDead.For(p)?.asked == true, "SKIP death did not produce an ask");
                return WarDead.For(p);
            }
            finally { WarDead.Armed = armed; }
        }

        // Generated merchants sometimes arrive overloaded. Send that whole visit
        // away before trying a new one, without changing its cargo or capacity.
        internal static Pawn Visit(Faction f, Corpse body)
        {
            for (int attempt = 0; attempt < 4; attempt++)
            {
                Pawn trader = NewVisit(f);
                Lord lord = trader.GetLord();
                float free = FreeCapacity(lord, Home);
                if (free >= body.GetStatValue(StatDefOf.Mass)) return trader;
                Log.Message($"[LivingWorld:courier] visit {lord.loadID} lacks capacity ({free} kg), releasing group");
                foreach (Pawn p in lord.ownedPawns.ToArray()) p.ExitMap(false,Rot4.North);
            }
            throw new FixtureSkip("no trade visit had capacity for the body in four tries");
        }

        private static Pawn NewVisit(Faction f)
        {
            var parms = StorytellerUtility.DefaultParmsNow(IncidentDefOf.TraderCaravanArrival.category, Home);
            parms.faction = f;
            parms.forced = true;
            parms.traderKind = f.def.caravanTraderKinds.First(k => k.tradeCurrency == TradeCurrency.Silver && k.permitRequiredForTrading == null);
            var prior = Home.lordManager.lords.ToList();
            if (!IncidentDefOf.TraderCaravanArrival.Worker.TryExecute(parms)) throw new FixtureSkip("trade incident refused");
            Lord lord = Home.lordManager.lords.Single(l => !prior.Contains(l) && l.LordJob is LordJob_TradeWithColony);
            return TraderCaravanUtility.FindTrader(lord);
        }

        private static bool HasCommand(Corpse body, string key) => body.GetGizmos().OfType<Command_Action>()
            .Any(c => ("LW_Courier_" + key).CanTranslate() && c.defaultLabel == ("LW_Courier_" + key).Translate().Resolve());

        private static object Quote(int trader, out string why)
        {
            object[] args = { record, bodyId, Home.Parent.ID, trader, null, null };
            bool ok = (bool)AccessTools.Method(Service, "TryQuote").Invoke(null, args);
            why = (string)args[5];
            return ok ? args[4] : null;
        }
        private static bool Confirm(object q) => (bool)AccessTools.Method(Service, "Confirm").Invoke(null,new[] { q });

        private static int earnings;
        private const int Profit = 137;
        private static float paidProfit, netProfit;
        private static void PaidHome(Settlement home, out float __state) => __state = Comp.ExistingStateFor(home.Faction).treasury;
        private static void Earned(Settlement home, float profit, float __state)
        {
            if (Bridge.ArrivingParty?.ID != partyId) return;
            earnings++;
            paidProfit += profit;
            netProfit += Comp.ExistingStateFor(home.Faction).treasury - __state;
        }
        private static void ObservePayout()
        {
            observers = new Harmony(LivingWorldStartup.HarmonyId + ".courierprofit");
            observers.Patch(AccessTools.Method(typeof(Trade),nameof(Trade.Earn)),prefix:new HarmonyMethod(typeof(CourierChecks),nameof(PaidHome)),postfix:new HarmonyMethod(typeof(CourierChecks),nameof(Earned)));
        }

        private static void ReservedTrader()
        {
            // The suite's second visit is to the same town. Its first merchant is
            // still on the long road and is the one who could be summoned.
            if (suite && longTrader <= 0) return; // worlds without the long trip have no such merchant
            int id = suite ? longTrader : traderId;
            Figure f = Comp.figures.Single(a => a.pawn?.thingIDNumber == id);
            Require(Couriers.Reserved(Find.WorldPawns.AllPawnsAlive.Single(a => a.thingIDNumber == traderId)), "unreserved acting trader");
            Require(!Find.WorldPawns.AllPawnsAlive.Any(a => a.thingIDNumber != traderId &&
                Party.courier.exited.Contains(a.thingIDNumber) && Couriers.Reserved(a)), "unreleased escort after loading");
            Require(Find.WorldPawns.GetSituation(f.pawn) == WorldPawnSituation.Free && f.Alive && !f.Available && Couriers.Reserved(f.pawn), "reserved trader available");
            bool patient = true;
            Patch_Hospital_ValidPatient.Postfix(f.pawn, ref patient);
            Require(!patient, "Hospital took the reserved trader");
            var was = (f.commissionDef,f.commissionDue,f.commissionSummoned);
            try
            {
                f.commissionDef = ThingDefOf.Steel;
                f.commissionDue = Now;
                f.commissionSummoned = FactionState.Never;
                Commissions.DailyCheck(Comp);
                Require(f.commissionSummoned == FactionState.Never && !f.pawn.Spawned, "reserved trader summoned");
            }
            finally { (f.commissionDef,f.commissionDue,f.commissionSummoned) = was; }
        }

        private static int goodwill, receipts, deeds;
        private static float townFame, treasury;
        private static int Receipts => Comp.chronicle.entries.Count(e => e.defName == LWChronicleDefOf.LW_WarDeadReturned.defName);
        private static bool controlsDone, declinedStale;
        private static int legCount, retryTick;
        private static object later;
        private static void ExhaustAfterFirst()
        {
            if (++legCount == 1) WorldParty.ForcePathBudgetSpent(30);
        }

        // Calls the real quote gate, once while paused and once after time advances. A retry of leg one would never finish.
        private static bool CheckRetries()
        {
            if (retryTick == 0)
            {
                observers = new Harmony(LivingWorldStartup.HarmonyId + ".courierretry");
                observers.Patch(AccessTools.Method(typeof(WorldParty), "FindTimedPath"), postfix: new HarmonyMethod(typeof(CourierChecks), nameof(ExhaustAfterFirst)));
                retryTick = Now;
                Require(Quote(-1,out string why) == null && legCount == 1 && why == "LW_Courier_Retry".Translate().Resolve(), "budget stop " + why);
                Require(Quote(-1,out _) == null && legCount == 1, "paused retry spent a leg");
                return false;
            }
            if (later == null)
            {
                later = Quote(-1,out string why);
                Require(later != null && legCount == 2, "second leg not resumed " + why);
                legCount = 0;
                return false;
            }
            if (legCount == 0)
            {
                Require(!Confirm(later) && legCount == 1 && Party == null, "confirmation did not defer");
                Require(!Confirm(later) && legCount == 1, "paused confirmation spent a leg");
                return false;
            }
            Require(Confirm(later) && legCount == 2, "confirmation never resumed");
            return true;
        }

        private static void StopObserving()
        {
            if (savedRandomMentalStates is bool enabled)
            {
                DebugSettings.enableRandomMentalStates = enabled;
                savedRandomMentalStates = null;
            }
            if (observers == null) return;
            observers.UnpatchAll(observers.Id);
            observers = null;
        }

        // Sample paired calls on the same thread. Neither collection nor the baseline allocates a delegate per invocation.
        private static void Measure(string name, int count, Action hook, Action baseline, double ms, long bytes)
        {
            for (int i = 0; i < 128; i++) { baseline(); hook(); }
            var elapsed = new double[count];
            var allocated = new long[count];
            static (long time,long space) SampleOne(Action act)
            {
                long space = GC.GetAllocatedBytesForCurrentThread();
                long then = System.Diagnostics.Stopwatch.GetTimestamp();
                act();
                return (System.Diagnostics.Stopwatch.GetTimestamp() - then, GC.GetAllocatedBytesForCurrentThread() - space);
            }
            for (int i = 0; i < count; i++)
            {
                var off = SampleOne(baseline);
                var on = SampleOne(hook);
                elapsed[i] = (on.time - off.time) * 1000d / System.Diagnostics.Stopwatch.Frequency;
                allocated[i] = on.space - off.space;
            }
            Array.Sort(elapsed);
            Array.Sort(allocated);
            int k = count * 95 / 100;
            Trace($"perf {name} n={count} ms={elapsed[count/2]:F6}/{elapsed[k]:F6}/{elapsed[^1]:F6} bytes={allocated[count/2]}/{allocated[k]}/{allocated[^1]}");
            Require(elapsed[k] <= ms && allocated[k] <= bytes, "performance budget " + name);
        }

        private delegate void ExitPrefix(Pawn pawn,out (int,float,bool) state);
        private static void ExitBudget(Pawn pawn, int count)
        {
            var prefix = AccessTools.Method(typeof(Patch_CourierExit),"Prefix").CreateDelegate<ExitPrefix>();
            var postfix = AccessTools.Method(typeof(Patch_CourierExit),"Postfix").CreateDelegate<Action<Pawn,(int,float,bool)>>();
            void Invoke(bool enabled)
            {
                (int,float,bool) state = (-1,0,false);
                if (enabled) prefix(pawn,out state);
                GC.KeepAlive(pawn);
                if (enabled) postfix(pawn,state);
            }
            Measure("exit-" + count,10000,() => Invoke(true),() => Invoke(false),.01,0);
        }

        private static void LocalBudget(Pawn pawn, string phaseName)
        {
            Job job = pawn.CurJob;
            Require(Couriers.ValidJob(pawn,job) && Couriers.Reserved(pawn), "invalid job before timing");
            void Step(bool enabled)
            {
                Job current = pawn.CurJob;
                if (current != job || enabled && (!Couriers.ValidJob(pawn,current) || !Couriers.Reserved(pawn)))
                    throw new InvalidOperationException("job changed during timing");
            }
            Measure(phaseName,10000,() => Step(true),() => Step(false),.25,4096);
        }

        private static void EmptyBudget()
        {
            var tick = AccessTools.Method(Service,"Tick").CreateDelegate<Action<LivingWorldComponent>>();
            var reserve = AccessTools.Method(Service,"Reserved").CreateDelegate<Func<Pawn,bool>>();
            var colonist = Home.mapPawns.FreeColonistsSpawned.First();
            var comp = Comp;
            Require(!Couriers.Trips.Any(), "nonempty exit fixture");
            ExitBudget(colonist,0);
            void Reserve(bool on)
            {
                if (colonist.Spawned && on) _ = reserve(colonist);
            }
            void Schedule(bool on)
            {
                if (comp != Comp || Now % 250 != 0) throw new InvalidOperationException("not a scheduled tick");
                if (on) tick(comp);
            }
            Measure("reserved-0",10000,() => Reserve(true),() => Reserve(false),.01,0);
            Measure("scheduled-0",1000,() => Schedule(true),() => Schedule(false),.01,0);
        }

        private static readonly List<double> samples = new();
        private static readonly List<int> timedTrips = new();
        private static int deferredQuotes, timedAsk = -1;
        private static bool timed;
        private static readonly FieldInfo pathTime = AccessTools.Field(typeof(WorldParty), "pathSearchTicksThisTick");
        private static readonly FieldInfo pathCount = AccessTools.Field(typeof(WorldParty), "admissions");
        private static readonly FieldInfo pathTick = AccessTools.Field(typeof(WorldParty), "admissionsTick");

        // One real player operation at a time. Never reset a travel budget to take a measurement.
        private static void Benchmark()
        {
            if (samples.Count < 100)
            {
                if (!controlsDone)
                {
                    if (Now % 250 != 0) return;
                    Controls(WarDead.BodyOf(Ask));
                }
                int before = (int)pathTick.GetValue(null) == Now ? (int)pathCount.GetValue(null) : 0;
                long ticks = before == 0 ? 0 : (long)pathTime.GetValue(null);
                object q = Quote(traderId,out string refusal);
                if (q == null)
                {
                    Require(refusal == "LW_Courier_Retry".Translate().Resolve(), "bench quote " + refusal);
                    deferredQuotes++;
                    return;
                }
                Require((int)pathCount.GetValue(null) == before + 1 && before < 3, "quote admission count");
                samples.Add(((long)pathTime.GetValue(null) - ticks) * 1000d / System.Diagnostics.Stopwatch.Frequency);
                AccessTools.Method(Service,"Decline").Invoke(null,null);
                Require(!Confirm(q) && Party == null, "declined quote launched");
                if (samples.Count == 100)
                {
                    samples.Sort();
                    Trace($"perf quotes=100 legs=100 admissions=100 deferred={deferredQuotes} searchMs={samples[50]:F6}/{samples[95]:F6}/{samples[^1]:F6} over3ms={samples.Count(d => d > 3)}");
                }
                return;
            }
            if (timedTrips.Count < 4)
            {
                if (timedAsk < 0) timedAsk = timedTrips.Count == 0 ? record : MakeAsk(Town).id;
                WarDeadRecord r = Comp.warDead.Single(a => a.id == timedAsk);
                Corpse body = WarDead.BodyOf(r);
                body.SetForbidden(false,false);
                object[] args = { r.id, r.corpseId, Home.Parent.ID, -1, null, null };
                if (!(bool)AccessTools.Method(Service,"TryQuote").Invoke(null,args))
                {
                    Require((string)args[5] == "LW_Courier_Retry".Translate().Resolve(), "bench kin " + args[5]);
                    return;
                }
                Require(Confirm(args[4]), "bench confirm");
                Trace($"benchmark approach trip={timedAsk} body={body.thingIDNumber} at={body.Position} forbidden={body.IsForbidden(Faction.OfPlayer)}");
                timedTrips.Add(WorldParty.All.Single(p => p.recordId == timedAsk && Read(p,"courier") != null).ID);
                timedAsk = -1;
                return;
            }
            if (Now % 250 != 0) return;
            var parties = WorldParty.All.Where(p => timedTrips.Contains(p.ID)).ToArray();
            foreach (var party in parties)
            {
                var c = party.courier;
                Corpse actual = WarDead.BodyOf(Comp.warDead.Find(a => a.id == party.recordId));
                Trace($"benchmark sample trip={party.recordId} stage={c.stage} actual={actual?.PositionHeld} held={actual?.ParentHolder} expected={c.pickupCell} forbidden={actual?.IsForbidden(Faction.OfPlayer)} reason={c.reasonKey}");
            }
            Require(parties.Length == 4 && parties.All(p => Read(Read(p,"courier"),"stage").ToString() == "Approaching"), "missing benchmark trip");
            var tick = AccessTools.Method(Service,"Tick").CreateDelegate<Action<LivingWorldComponent>>();
            var reserve = AccessTools.Method(Service,"Reserved").CreateDelegate<Func<Pawn,bool>>();
            var move = AccessTools.Method(Service,"BeforeMove").CreateDelegate<Func<WorldParty,bool>>();
            var colonist = Home.mapPawns.FreeColonistsSpawned.First();
            var comp = Comp;
            ExitBudget(colonist,4);
            void Reserve(bool on)
            {
                if (colonist.Spawned && on) _ = reserve(colonist);
            }
            void Schedule(bool on)
            {
                if (comp != Comp || Now % 250 != 0) throw new InvalidOperationException("not a scheduled tick");
                if (on) tick(comp);
            }
            Measure("reserved-4",10000,() => Reserve(true),() => Reserve(false),.01,0);
            void Move(bool on)
            {
                foreach (WorldParty p in parties)
                    if (p.Spawned && p.courier != null && on && !move(p))
                        throw new InvalidOperationException("approach cancelled during timing " + p.ID);
            }
            Measure("step-4",10000,() => Move(true),() => Move(false),.25,4096);
            Measure("scheduled-4",1000,() => Schedule(true),() => Schedule(false),.25,4096);
            InterruptApproaches(parties.Where(p => p.recordId != record).ToArray());
            foreach (WorldParty p in parties)
            {
                AccessTools.Method(Service,"Cancel").Invoke(null,new object[] { p });
                if (p.recordId != record) WarDead.End(Comp.warDead.Single(r => r.id == p.recordId),WarDeadEnd.Off);
            }
            tick(comp);
            RequestedFallback(Comp.FactionById(otherId));
            timed = true;
        }

        // Reuse the three spare bookings only after timing the intact approaches.
        private static void InterruptApproaches(WorldParty[] trips)
        {
            WarDeadRecord Record(WorldParty p) => Comp.warDead.Single(r => r.id == p.recordId);
            var moved = trips[0];
            Corpse body = WarDead.BodyOf(Record(moved));
            Thing obstruction = GenSpawn.Spawn(ThingDefOf.Steel,body.Position,Home);
            obstruction.Destroy();
            Require(body.Map == Home && body.Position != moved.courier.pickupCell, "SKIP displacement");
            bool stopped = !Couriers.BeforeMove(moved) && moved.courier.cleanup == CleanupAction.ReleaseLocal;
            Trace($"moved approach party={moved.ID} expected={moved.courier.pickupCell} actual={body.Position} holder={body.ParentHolder} reason={moved.courier.reasonKey}");

            var stale = trips[1];
            var r = Record(stale);
            Require(ResurrectionUtility.TryResurrect(r.pawn,new ResurrectionParams { noLord = true }) && r.pawn.Spawned, "SKIP resurrection");
            r.pawn.Kill(null);
            Corpse replacement = r.pawn.Corpse;
            Require(replacement != null && replacement.thingIDNumber != r.corpseId, "SKIP no second corpse");
            bool rejected = WarDead.BodyOf(r) == null && !Couriers.BeforeMove(stale) && replacement.Spawned && stale.courier.contents.Count == 0;

            // JobDriver_EnterPortal notifies the lord of ExitedMap without a Pawn.ExitMap call.
            var portal = trips[2];
            portal.Tile = Home.Tile;
            Couriers.Arrive(portal);
            var c = portal.courier;
            Pawn actor = Couriers.Collector(c);
            Require(c.stage == TripStage.Collecting && Couriers.ValidJob(actor,actor.CurJob), "SKIP portal pickup");
            actor.GetLord().Notify_PawnLost(actor,PawnLostCondition.ExitedMap);
            bool interrupted = !Couriers.ValidJob(actor,actor.CurJob) && c.exited.Count == 0 && !c.lordEnded;
            actor.jobs.EndCurrentJob(JobCondition.InterruptForced);
            Trace($"moved stopped={stopped} re-kill rejected={rejected} portal interrupted={interrupted} exits={c.exited.Count}");
            if (!stopped) failures.Add("moved pickup accepted");
            if (!rejected) failures.Add("replacement corpse accepted");
            if (!interrupted || c.cleanup != CleanupAction.ReleaseLocal || c.debitAttempted || WarDead.BodyOf(Record(portal))?.Map != Home)
                failures.Add("portal did not interrupt pickup");
        }

        private static void RequestedFallback(Faction carrier)
        {
            var parms = new IncidentParms { faction = carrier, forced = true, target = Home,
                traderKind = carrier.def.caravanTraderKinds.First(k => k.requestable && k.TitleRequiredToTrade == null) };
            var queue = AccessTools.FieldRefAccess<IncidentQueue,List<QueuedIncident>>(Find.Storyteller.incidentQueue,"queuedIncidents");
            var before = (RequestedTraders.StatLaunched,RequestedTraders.StatRerouted,Bridge.StatMerchants);
            var source = (Settlement)LivingWorldComponent.WorldObjectById(suiteSource);
            Require(Bridge.TryDispatchRequestedTraders(IncidentDefOf.TraderCaravanArrival,parms,source), "SKIP requested trader");
            var request = WorldParty.All.Single(p => p.deferredParms == parms);
            try
            {
                request.kind.Worker.DestinationLost(request);
                var queued = queue.Where(q => q.FiringIncident.parms == parms).ToArray();
                Trace($"requested fallback queued={queued.Length} courier={request.courier != null}");
                Require(queued.Length == 1 && queued[0].RetryDurationTicks == 240000 && request.deferredParms == null &&
                    request.courier == null && Couriers.For(record) == null && WarDead.BodyOf(Ask)?.Map == Home, "lost trader request or premature booking");
            }
            finally
            {
                queue.RemoveAll(q => q.FiringIncident.parms == parms);
                request.Disband();
                (RequestedTraders.StatLaunched,RequestedTraders.StatRerouted,Bridge.StatMerchants) = before;
            }
        }

        // Coverage for the two world-dependent setup gates: a full pickup ring must skip
        // MakeAsk and a hostile carrier must skip NewVisit. Everything is restored.
        private static void SkipGateProbe()
        {
            Pawn colonist = Home.mapPawns.FreeColonistsSpawned.First();
            IntVec3 root = colonist.Position;
            var filled = new List<Thing>();
            try
            {
                for (int dx = -7; dx <= 7; dx++) // wider than the 4 cells MakeAsk looks in: a body was put 5 cells away once
                    for (int dz = -7; dz <= 7; dz++)
                    {
                        IntVec3 c = root + new IntVec3(dx, 0, dz);
                        if (!c.InBounds(Home) || !c.Standable(Home) || c.GetFirstItem(Home) != null) continue;
                        Thing t = ThingMaker.MakeThing(ThingDefOf.Steel);
                        GenSpawn.Spawn(t, c, Home);
                        filled.Add(t);
                    }
                WarDeadRecord probe = null;
                IntVec3 found = IntVec3.Invalid;
                try { probe = MakeAsk(Town); found = probe.pawn.PositionHeld; }
                catch (FixtureSkip) { }
                finally { foreach (Thing t in filled) if (!t.Destroyed) t.Destroy(); }
                if (probe != null)
                {
                    WarDead.End(probe, WarDeadEnd.Off);
                    Comp.figures.RemoveAll(fig => fig.id == probe.figureId);
                    Figures.ResetCache();
                    Corpse stray = WarDead.BodyOf(probe);
                    if (stray != null && !stray.Destroyed && (stray.Spawned || stray.holdingOwner != null)) stray.Destroy();
                }
                Require(probe == null, $"crowded pickup did not skip: colonist {root}, body at {found}, {filled.Count} cells were filled");
            }
            finally { foreach (Thing t in filled) if (!t.Destroyed) t.Destroy(); }
            Faction carrier = Comp.FactionById(otherId);
            var relation = carrier.RelationWith(Faction.OfPlayer);
            var saved = (relation.kind, relation.baseGoodwill);
            var priorLords = Home.lordManager.lords.ToList();
            try
            {
                relation.kind = FactionRelationKind.Hostile;
                bool refused = false;
                try { NewVisit(carrier); }
                catch (FixtureSkip) { refused = true; }
                foreach (Lord lord in Home.lordManager.lords)
                    if (!priorLords.Contains(lord))
                        foreach (Pawn member in lord.ownedPawns.ToArray())
                            if (member.Spawned) member.ExitMap(false, Rot4.North);
                Require(refused, "hostile carrier did not skip the trade incident");
            }
            finally { (relation.kind, relation.baseGoodwill) = saved; }
            Trace("gate probes passed: crowded pickup and hostile carrier both skip");
        }

        private static void Controls(Corpse body)
        {
            if (selector == "c11") EmptyBudget();
            SkipGateProbe();
            var price = AccessTools.Method(Service,"Price").CreateDelegate<Func<int,float,int>>();
            Require(price(5,70) == 60 && price(20,70) == 120 && price(32,70) == 168 && price(0,70) < 0 && price(1,float.NaN) < 0
                && price(int.MaxValue, float.MaxValue) < 0, "weight and distance prices");
            int cap = LivingWorldMod.Stored.maxParties;
            int id = Comp.IdHighWater, count = WorldParty.All.Count;
            int before = Demands.ColonySilver(Home);
            var rng = AccessTools.Field(typeof(Rand), "iterations");
            object prior = rng.GetValue(null);
            var calls = AccessTools.Field(typeof(WorldParty), "pathRequestsThisTick");
            object budget = calls.GetValue(null);
            for (int i = 0; i < 3; i++)
            {
                Require(HasCommand(body,"Hire") && HasCommand(body,"Kin"), "offer vanished");
                _ = WarDead.CorpseLine(body);
                Require(WarDead.Matters(Now).Count(m => m.sortId == record) == 1, "wrong task count");
            }
            Require(Equals(prior,rng.GetValue(null)) && Equals(budget,calls.GetValue(null)), "passive read searched or drew");
            int deadline = Ask.deadlineTick;
            try
            {
                if (selector == "c03")
                {
                    var second = MakeAsk(Town);
                    Corpse other = WarDead.BodyOf(second);
                    other.SetForbidden(false,false);
                    try
                    {
                        foreach (string key in new[] { "Hire", "Kin" })
                        {
                            Command_Action Offer(Corpse b) => b.GetGizmos().OfType<Command_Action>().Single(g => g.defaultLabel == Couriers.Text(key));
                            Require(!Offer(body).GroupsWith(Offer(other)), "two selected bodies share " + key);
                        }
                        WorldParty.ForcePathBudgetSpent(30);
                        Require(!Couriers.TryQuote(second.id,second.corpseId,Home.Parent.ID,-1,out _,out string why) && why == Couriers.Text("Retry"), "second ask did not defer: " + why);
                        Require(Quote(-1,out why) == null && why == Couriers.Text("Retry"), "unrelated pending ask invalidated first " + why);
                        Couriers.Decline();
                        Require(!Couriers.Retrying(record) && !Couriers.Retrying(second.id), "declined pending quote survived");
                    }
                    finally { WarDead.End(second,WarDeadEnd.Off); other.Destroy(); }
                    id = Comp.IdHighWater;
                }
                if (selector == "c06")
                {
                    Pawn claimant = Home.mapPawns.FreeColonistsSpawned.First();
                    Job job = JobMaker.MakeJob(JobDefOf.HaulToCell,body,claimant.Position);
                    Require(Home.reservationManager.Reserve(claimant,job,body,errorOnFailed:false),"SKIP ordinary reservation");
                    try { Require(Quote(traderId,out _) == null,"reserved body offered"); }
                    finally { Home.reservationManager.Release(body,claimant,job); }
                    object[] wrong = { record, bodyId, Home.Parent.ID + 1, traderId, null, null };
                    Require(!(bool)AccessTools.Method(Service,"TryQuote").Invoke(null,wrong),"wrong colony confirmed");
                    wrong[1] = bodyId + 1;
                    wrong[2] = Home.Parent.ID;
                    Require(!(bool)AccessTools.Method(Service,"TryQuote").Invoke(null,wrong),"decoy body accepted");
                }
                body.SetForbidden(true,false);
                Require(Quote(traderId,out _) == null, "forbidden accepted");
                body.SetForbidden(false,false);
                LivingWorldMod.Stored.maxParties = Math.Max(1, count);
                // With the tick's path searches spent (c03) the offer waits for the next tick: that is no refusal.
                Require(Quote(traderId,out string full) != null || full == Couriers.Text("Retry"), "a full map refused a courier: " + full);
                Couriers.Decline();
                LivingWorldMod.Stored.maxParties = 0;
                Require(Quote(traderId,out full) == null && full == Couriers.Text("Cap"), "hard stop bypass: " + full);
                LivingWorldMod.Stored.maxParties = cap;
                Require(Quote(int.MaxValue,out _) == null, "nontrader accepted");
                foreach (string key in new[] { "worldParties", "figures", "warDead" })
                {
                    FieldInfo setting = AccessTools.Field(typeof(LivingWorldSettings),key);
                    bool value = (bool)setting.GetValue(LivingWorldMod.Stored);
                    try
                    {
                        setting.SetValue(LivingWorldMod.Stored,false);
                        Require(Quote(traderId,out _) == null, key + " off");
                    }
                    finally { setting.SetValue(LivingWorldMod.Stored,value); }
                }
                Require(before == Demands.ColonySilver(Home) && WorldParty.All.Count == count && Comp.IdHighWater == id, "read mutated simulation");
            }
            finally
            {
                body.SetForbidden(false,false);
                LivingWorldMod.Stored.maxParties = cap;
                Ask.deadlineTick = deadline;
            }
            controlsDone = true;
        }

        // The colony's people as the negotiator rule sees them.
        private static string ColonistStates() => string.Join(" ", Home.mapPawns.FreeColonistsSpawned.Select(p =>
            $"{p.LabelShort}:mobile={Mobile(p, Home)}:awake={p.Awake()}:downed={p.Downed}:mental={p.MentalStateDef?.defName ?? "none"}:social={CanTalk(p)}"));
        private static bool CanTalk(Pawn p) => p.skills?.GetSkill(SkillDefOf.Social).TotallyDisabled == false;

        // The case needs somebody to hire the courier. A colony that lost everyone who could gets one newcomer beside the trader, once per visit.
        private static int negotiatorFor = -1;
        private static void EnsureNegotiator()
        {
            if (negotiatorFor == traderId || Home.mapPawns.FreeColonistsSpawned.Any(p => Mobile(p, Home) && CanTalk(p))) return;
            negotiatorFor = traderId;
            string states = ColonistStates();
            Pawn newcomer = PawnGenerator.GeneratePawn(new PawnGenerationRequest(PawnKindDefOf.Colonist, Faction.OfPlayer, forceGenerateNewPawn: true,
                canGeneratePawnRelations: false, validatorPostGear: CanTalk));
            Require(newcomer != null && CanTalk(newcomer), "SKIP no negotiator could be generated, colonists: " + states);
            Require(CellFinder.TryRandomClosewalkCellNear(Trader.Position, Home, 6, out IntVec3 cell, c => c.GetFirstItem(Home) == null), "SKIP no free cell for a negotiator");
            GenSpawn.Spawn(newcomer, cell, Home);
            Trace($"no colonist can negotiate ({states}): added {newcomer.LabelShort}");
        }

        // A player can book on the letter of the arrival, while the merchant stands where they came in. On an edge cell the
        // dismissal's exit order is done at once: without the pickup job they are gone before the booking returns.
        // The dismissal passes over a merchant without a job, as they are in the tick they come. True: not ready yet.
        private static bool ToEdge()
        {
            Pawn trader = Trader;
            if (Couriers.Edge(Home,trader.Position) && trader.CurJob != null)
            {
                Trace($"merchant {traderId} books at the edge {trader.Position} from {trader.CurJobDef.defName}");
                return false;
            }
            IntVec3 cell = CellRect.WholeMap(Home).EdgeCells.Where(c => Couriers.Edge(Home,c) && trader.CanReach(c,PathEndMode.OnCell,Danger.Some))
                .OrderBy(c => c.DistanceToSquared(trader.Position)).FirstOrDefault(IntVec3.Invalid);
            Require(cell.IsValid, "SKIP no edge cell for the merchant");
            trader.Position = cell;
            trader.Notify_Teleported();
            return true;
        }

        private static void Book()
        {
            Corpse body = WarDead.BodyOf(Ask);
            if (!IsKin)
            {
                if (selector == "c08" || suite)
                    foreach (Pawn pawn in Home.mapPawns.FreeColonistsSpawned.ToArray())
                    {
                        if (pawn.needs?.rest != null) pawn.needs.rest.CurLevelPercentage = 1f;
                        if (!pawn.Awake() && !pawn.Downed) RestUtility.WakeUp(pawn);
                    }
                EnsureNegotiator();
                string reason = Merchant(Trader.GetLord(),Trader,Comp.FactionById(requesterId),Home,body,out float free);
                if (reason != null || free < body.GetStatValue(StatDefOf.Mass))
                {
                    // Capacity is judged after every other rule but "carry": before that it was never computed.
                    string why = reason is null or "carry" ? $"{reason ?? "capacity"} free={free}" : reason == "negotiator" ? $"negotiator colonists: {ColonistStates()}" : reason;
                    if ((Now - AutoTest.StartTick) % 500 == 1) Trace($"waiting trader={traderId} reason={why}");
                    Require(Now - attemptStart < 13500, "SKIP trader " + why);
                    return;
                }
                Trace($"trader={traderId} roster={Trader.GetLord().ownedPawns.Count} free={free} kg={body.GetStatValue(StatDefOf.Mass)} silver={Demands.ColonySilver(Home)}");
            }
            bool retry = HasCommand(body,"RetryLabel");
            bool hire = retry || HasCommand(body,"Hire"), family = retry || HasCommand(body,"Kin");
            if (!hire || !family)
            {
                WarDeadRecord ar = Ask;
                WorldParty hp = ar == null ? null : Couriers.For(ar.id);
                Corpse hb = WarDead.BodyOf(ar);
                Trace($"command diag: rec={ar?.id.ToString() ?? "none"} asked={ar?.asked.ToString() ?? "-"} bodyRef={ReferenceEquals(hb, body)} bodyNull={hb == null} party={hp?.ID.ToString() ?? "none"} local={hp?.courier.Local.ToString() ?? "-"} active={WarDead.Active} retrying={Couriers.Retrying(ar?.id ?? -1)} innerNull={body?.InnerPawn == null}");
            }
            if (!hire && !IsKin) Trace("FAIL c01 missing Hire courier command");
            if (!family && (selector == "suite" || IsKin)) Trace("FAIL c02 missing Ask kin to collect command");
            Require(IsKin ? family : hire, IsKin ? "missing Ask kin to collect command" : "missing Hire courier command");
            funds = Demands.ColonySilver(Home);
            treasury = Comp.ExistingStateFor(Comp.FactionById(otherId)).treasury;
            goodwill = Town.Faction.PlayerGoodwill;
            townFame = Town.GetComponent<CompSettlementLife>().fame;
            receipts = Receipts;
            deeds = Comp.deeds.Count;
            if (!controlsDone && selector is "c03" or "c06" or "c11" or "suite") Controls(body);
            if (selector == "c03")
            {
                if (!declinedStale)
                {
                    object stale = Quote(-1,out string why);
                    if (stale == null && why == "LW_Courier_Retry".Translate().Resolve()) return;
                    Require(stale != null, "stale terms setup " + why);
                    int deadline = Ask.deadlineTick;
                    try
                    {
                        Ask.deadlineTick--;
                        Require(!Confirm(stale) && Party == null, "changed deadline accepted");
                    }
                    finally { Ask.deadlineTick = deadline; }
                    Require(!Confirm(stale), "changed terms retained consent");
                    declinedStale = true;
                    return;
                }
                bool done = false;
                try { done = CheckRetries(); }
                catch { StopObserving(); throw; }
                if (!done) return;
                StopObserving();
                booked = true;
                partyId = WorldParty.All.Single(p => p.recordId == record && Read(p,"courier") != null).ID;
                return;
            }
            if (selector == "c01")
            {
                var ctx = Bridge.ContextOf(Trader.GetLord());
                Require(ctx != null && !ctx.originUnlinked, "missing linked trader");
                try
                {
                    ctx.originUnlinked = true;
                    Require(Quote(traderId, out string why) == null && why == Couriers.Text("NoTrader"), "unlinked trader offered collection: " + why);
                }
                finally { ctx.originUnlinked = false; }
            }
            // Each new body is a death at the colony, and the requester's goodwill falls with every one.
            if (selector == "c08" && Comp.FactionById(requesterId) is { } asking && !Peace(asking, Faction.OfPlayer)) Neutralize(asking, Faction.OfPlayer);
            if (selector == "c06" && ToEdge()) return;
            object q = Quote(traderId,out string refusal);
            if (q == null && refusal == "LW_Courier_Retry".Translate().Resolve()) return;
            if (q == null && Trader != null)
                Trace("roster " + string.Join(" ", Trader.GetLord().ownedPawns.Select(a => $"{a.thingIDNumber}:{a.GetTraderCaravanRole()}:{Mobile(a,Home)}")));
            if (q == null)
                Trace($"no quote: requester {requesterId}, ask of {Ask?.factionId}, town of {Town?.Faction?.loadID}, " + string.Join(" ", new[] { requesterId, Ask?.factionId ?? -1 }.Distinct()
                    .Select(id => Comp.FactionById(id)).Where(f => f != null).Select(f => $"{f.Name}: {f.RelationWith(Faction.OfPlayer).kind}/{Faction.OfPlayer.RelationWith(f).kind} goodwill {f.PlayerGoodwill}")));
            Require(q != null, "quote " + refusal);
            Require(Leg(Home.Tile,Town.Tile,out int edges,out int ticks) && (int)Read(q,"Edges") == edges && (int)Read(q,"TravelTicks") == ticks, "route disagrees");
            fee = (int)Read(q,"Fee");
            Require(fee == (IsKin ? 0 : 40 + (int)Math.Ceiling(edges * (double)body.GetStatValue(StatDefOf.Mass) * 2 / 35)), "price");
            bool registration = selector == "c08" && Boundary == "registration", dismissal = selector == "c08" && Boundary == "dismissal";
            if (registration)
            {
                later = q;
                observers = new Harmony(LivingWorldStartup.HarmonyId + ".courierregistration");
                observers.Patch(AccessTools.DeclaredMethod(typeof(WorldParty),nameof(WorldParty.SpawnSetup)),
                    postfix:new HarmonyMethod(typeof(CourierChecks),nameof(RegistrationFault)));
            }
            if (dismissal)
            {
                observers = new Harmony(LivingWorldStartup.HarmonyId + ".courierdismissal");
                observers.Patch(AccessTools.Method(typeof(Transition),nameof(Transition.Execute)),
                    prefix:new HarmonyMethod(typeof(CourierChecks),nameof(BeforeDismissal)),
                    postfix:new HarmonyMethod(typeof(CourierChecks),nameof(DismissalFault)));
            }
            try
            {
                Require(Confirm(q) != (registration || dismissal), "unexpected booking result " + (selector == "c08" ? Boundary : selector));
                if (dismissal) Require(Trader?.jobs != null && Trader.CurJobDef != LWCourierDefOf.LW_CourierPickup && !Trader.jobs.jobQueue.Any(j => j.job.def == LWCourierDefOf.LW_CourierPickup),
                    "a merchant whose trip was called off still has the pickup to do");
                Require(!Confirm(q), "duplicate confirmation");
                Require(Demands.ColonySilver(Home) == funds, "payment on booking");
            }
            finally { if (registration || dismissal) { StopObserving(); later = null; } }
            booked = true;
            partyId = WorldParty.All.Single(p => p.recordId == record && Read(p,"courier") != null).ID;
            bookedJobId = (int)Read(Load, "jobId");
            if (selector == "c06") Require(Trader?.CurJob?.loadID == bookedJobId && Stage == "Collecting", "the merchant at the edge has no pickup job");
            if (selector is "c01" or "suite") CheckWeight();
            if (selector == "c08" && !registration && !dismissal) ArmFault(body);
            if (selector == "c11") LocalBudget(Trader,"pickup-reservations");
            Trace("booked " + Snapshot());
            if (lostStaged && selector == "c08" && !IsKin && Boundary == "destroy-after")
            {
                lostStaged = false;
                Lord lord = Home.lordManager.lords.FirstOrDefault(l => l.loadID == (int)Read(Load, "lordId"));
                Require(lord != null, "staged lord missing");
                Trace("staging cancelled departure: visit lord removed before the group exited");
                Home.lordManager.RemoveLord(lord);
            }
        }

        // A body that lost weight after booking, from a bite or a missing coat, still goes. A heavier one does not.
        private static void CheckWeight()
        {
            CourierLoad c = Party.courier;
            float kg = c.massKg;
            bool Valid() => (bool)AccessTools.Method(Service,"TermsValid").Invoke(null,new object[] { Party,null });
            try
            {
                Require(Valid(), "terms invalid after booking");
                c.massKg = kg + 1f;
                Require(Valid(), "a lighter body ends the collection");
                c.massKg = kg - 1f;
                Require(!Valid(), "a heavier body is collected");
            }
            finally { c.massKg = kg; }
        }

        private static bool approachWeighed;

        // A kin party checks its terms at every step of its way here. The body's mass is no part of that: the local check
        // weighs it every 250 ticks and the arrival once more.
        private static void CheckApproach()
        {
            approachWeighed = true;
            WorldParty p = Party;
            const int steps = 50;
            int weighed = Couriers.StatWeighed, allowed = 0;
            for (int i = 0; i < steps; i++)
                if (Couriers.BeforeMove(p)) allowed++;
            weighed = Couriers.StatWeighed - weighed;
            Trace($"approach: {steps} steps, {allowed} allowed, the body weighed {weighed} times");
            Require(allowed == steps, "an approach in order was stopped");
            CheckWeight();
            Require(weighed == 0, $"the body was weighed {weighed} times in {steps} steps of the approach");
        }

        // The gathering switch must not end any job (the collector is already off the map); the
        // walk and carry switches must end the booked job, the way a trapped group's switch does.
        private static void StageExitToil(string moment)
        {
            Lord lord = Home.lordManager.lords.FirstOrDefault(l => l.loadID == (int)Read(Load, "lordId"));
            Require(lord != null && lord.CurLordToil is LordToil_ExitMapAndEscortCarriers, "exit-toil staging setup");
            Transition switchTo = lord.Graph.transitions.FirstOrDefault(t => t.target is LordToil_ExitMap
                && t.sources.Contains(lord.CurLordToil)
                && t.postActions.Any(a => a is TransitionAction_EndAllJobs) == (moment != "gathering"));
            Require(switchTo != null, "exit-toil staging setup");
            switchTo.Execute(lord);
            Require(lord.CurLordToil is LordToil_ExitMap, "exit-toil staging did not apply");
            stagedToil = true;
            Trace("staged the trader's own " + moment + " switch to another exit toil");
        }

        // Upsets one member of the booked group (two when they can fight each other). The recovery is forced, so the
        // wait spans at least one check of the group and still ends well inside the visit's time limit.
        // Three moments lose a member for good while the body is carried: killed, downed and lost-collector.
        private static void StageUpset()
        {
            if (upsetId >= 0)
            {
                if (upsetLost != null) { CheckRelease(); return; }
                if (upsetMoment != "killed" || !carried) return;
                Pawn victim = Home.mapPawns.AllPawnsSpawned.FirstOrDefault(a => a.thingIDNumber == upsetId);
                Require(victim?.InMentalState == true && Stage == "Collecting", "the upset guard did not last until the carry");
                victim.Kill(null);
                Require(victim.Dead, "the upset guard survived");
                upsetLost = victim;
                Trace("killed the upset guard " + upsetId);
                return;
            }
            if (upsetMoment switch
                {
                    "gathering" => Stage != "Gathering",
                    "carry" or "collector" or "downed" or "lost-collector" => Stage != "Collecting" || !carried,
                    _ => Stage != "Collecting" || carried
                }) return;
            Lord lord = Home.lordManager.lords.FirstOrDefault(l => l.loadID == (int)Read(Load,"lordId"));
            Require(lord != null, "upset staging lost the visit");
            List<Pawn> calm = lord.ownedPawns.Where(a => Mobile(a,Home) && (upsetMoment is "collector" or "lost-collector" ? a.thingIDNumber == traderId
                : a.RaceProps.Humanlike && a.GetTraderCaravanRole() == TraderCaravanRole.Guard
                    && (upsetMoment is not ("killed" or "downed") || Spared(lord,a)))).ToList();
            Require(calm.Count > 0, "SKIP nobody to upset");
            upsetId = calm[0].thingIDNumber;
            if (upsetMoment is "downed" or "lost-collector")
            {
                Require(HealthUtility.TryAnesthetize(calm[0]) && calm[0].Downed && !calm[0].Dead && !lord.ownedPawns.Contains(calm[0]), "downing did not apply");
                upsetLost = calm[0];
                Trace($"downed {upsetId}:{calm[0].kindDef.defName}");
                return;
            }
            if (upsetMoment == "carry" && calm.Count > 1)
            {
                Upset(calm[0],MentalStateDefOf.SocialFighting,calm[1],300);
                Upset(calm[1],MentalStateDefOf.SocialFighting,calm[0],300);
            }
            else Upset(calm[0],DefDatabase<MentalStateDef>.GetNamed("WanderConfused"),null,upsetMoment == "killed" ? -1 : 600);
            if (upsetMoment == "collector")
                Require(Stage == "Collecting" && Hold.Count == 1 && Hold[0] == WarDead.BodyOf(Ask), "the upset collector's body is not parked");
        }

        // The trip may only go on without a guard if the others can carry the body.
        private static bool Spared(Lord lord, Pawn guard)
        {
            CourierLoad c = Party.courier;
            return c.exitedFreeKg + lord.ownedPawns.Where(a => a != guard && a.GetTraderCaravanRole() != TraderCaravanRole.Chattel)
                .Sum(a => MassUtility.Capacity(a) - MassUtility.GearAndInventoryMass(a)) >= c.massKg;
        }

        // Still at the colony, the trip has let go of the lost guard; whoever remains is the strength it must depart with.
        private static void CheckRelease()
        {
            CourierLoad c = Party.courier;
            if (upsetMoment == "lost-collector" || !c.Local || c.roster.Contains(upsetId)) return;
            Require(!c.exited.Contains(upsetId) && !Couriers.Reserved(upsetLost), "the lost guard is still held by the trip");
            Lord lord = Home.lordManager.lords.FirstOrDefault(l => l.loadID == c.lordId);
            upsetPower = c.departing.Values.Concat(lord?.ownedPawns ?? new List<Pawn>()).Sum(a => a.kindDef?.combatPower ?? 40f);
            // Counted anew until they leave: the group can lose others too.
            if (upsetReleased) return;
            upsetReleased = true;
            Trace($"released the lost guard {upsetId}, {c.roster.Count} go on");
        }

        private static void Upset(Pawn a, MentalStateDef state, Pawn other, int ticks)
        {
            Require(a.mindState.mentalStateHandler.TryStartMentalState(state,forced:true,forceWake:true,otherPawn:other) && !Mobile(a,Home),
                "upset staging did not apply");
            a.MentalState.forceRecoverAfterTicks = ticks;
            Trace($"upset {a.thingIDNumber}:{a.kindDef.defName} with {state.defName} at the {upsetMoment} moment");
        }

        private static void Advance()
        {
            if (selector == "c11" && !timed) { Benchmark(); return; }
            if (!approachWeighed && IsKin && Party?.courier?.stage == TripStage.Approaching) CheckApproach();
            if (upsetMoment != null && booked && Party != null) StageUpset();
            if (toilStaged && selector == "long" && booked && !stagedToil)
            {
                if (toilMoment == "gathering" && Stage == "Gathering") StageExitToil("gathering");
                else if (toilMoment == "walk" && Stage == "Collecting" && !carried) StageExitToil("walk");
                else if (toilMoment == "carry" && Stage == "Collecting" && carried) StageExitToil("carry");
            }
            if (reloadMoment == "reissue" && selector == "long" && booked && !reissueSwitched && Stage == "Collecting" && !carried)
            {
                StageExitToil("walk");
                reissueSwitched = true;
            }
            if (!booked)
            {
                if (selector == "c08" && !IsKin && traderId == -1)
                {
                    if (Home.lordManager.lords.Any(l => l.LordJob is LordJob_TradeWithColony && l.faction.loadID == otherId))
                    {
                        Require(Now - attemptStart < 15000, "prior trader did not leave");
                        // A cancelled trip can leave its own visit stuck on the map (a broken
                        // mental state keeps the trader from exiting). Send that group away once.
                        if (lostLord > 0 && !lostForced &&
                            Home.lordManager.lords.FirstOrDefault(l => l.loadID == lostLord) is Lord stuck)
                        {
                            lostForced = true;
                            Trace("forcing the cancelled trip's stuck visit off the map");
                            foreach (Pawn p in stuck.ownedPawns.ToArray())
                                if (p.Spawned) p.ExitMap(false, Rot4.North);
                        }
                        return;
                    }
                    traderId = Visit(Comp.FactionById(otherId),WarDead.BodyOf(Ask)).thingIDNumber;
                    attemptStart = Now;
                }
                Book();
                return;
            }
            // Ten independent faults share the three-day regression window. Advance only
            // c08's world legs through the normal mover. Leave pickup, debit, retries,
            // and the separately timed travel and save cases on the real game clock.
            if (suite && selector == "c08" && Party is WorldParty moving)
            {
                var stage = moving.courier.stage;
                if (stage is TripStage.Approaching or TripStage.Homeward || departed && stage == TripStage.Delivering)
                    for (int i = 0; i < 120 && moving.Spawned && moving.courier.stage == stage; i++)
                    {
                        moving.StepForTest(false);
                        if (moving.NeedsPathForTest) break;
                    }
            }
            Corpse body = WarDead.BodyOf(Ask);
            if (!carried && body?.ParentHolder is Pawn_CarryTracker tracker)
            {
                carried = true;
                Require(tracker.CarriedThing == body && body.InnerPawn.thingIDNumber == pawnId && tracker.pawn.CurJob?.def.defName == "LW_CourierPickup", "carry identity");
                Trace("carrying " + Snapshot());
                if (selector is "c01" or "c02" or "suite") CheckMovement(parked: true);
                if (selector == "c11") LocalBudget(tracker.pawn,"carry-roster");
                if (phase is "attach" or "closing" or "abandon") InterruptCarry(body);
                if (phase == "local-drop")
                {
                    Block(false);
                    WarDead.End(Ask,WarDeadEnd.Off);
                }
                if (selector == "c06") body.SetForbidden(true,false);
                if (selector == "c08" && Boundary.StartsWith("transfer"))
                {
                    bool detach = Boundary == "transfer-out";
                    ThingOwner from = detach ? tracker.innerContainer : Hold;
                    void Removed()
                    {
                        from.OnContentsChanged -= Removed;
                        Require(!body.Spawned && (detach ? body.holdingOwner == null : body.holdingOwner == Hold && Hold.IndexOf(body) >= 0), "wrong transfer boundary");
                        faulted = true;
                        throw new InvalidOperationException("courier fixture detached");
                    }
                    from.OnContentsChanged += Removed;
                }
            }
            if (selector == "c08" && Boundary.StartsWith("silver") && faulted && !verifiedDebit)
            {
                float net = Comp.ExistingStateFor(Comp.FactionById(otherId)).treasury - treasury;
                Trace($"{Boundary} destroyed={splitAmount}/{fee} treasuryDelta={net}");
                Require(net == 0 && !departed && Party?.courier.paid != true, "short debit credited");
                verifiedDebit = true;
            }
            if (phase == "local-drop" && blocked > 0) faulted = true;
            if (Party != null && Stage != lastStage)
            {
                Trace("phase " + Snapshot());
                lastLordId = (int)Read(Load, "lordId");
                CheckTripIcon("phase");
                if (Stage == "Stopping" && !faulted && Party.courier.cleanup == CleanupAction.ReleaseLocal)
                {
                    CourierLoad load = Party.courier;
                    Trace($"interrupted body spawned={body?.Spawned} at={body?.PositionHeld} picked={load.pickupCell} mass={body?.GetStatValue(StatDefOf.Mass)} was={load.massKg} " +
                        $"forbidden={body?.IsForbidden(Faction.OfPlayer)} origin={Party.Origin?.Faction?.Name}/{Party.Faction?.Name}");
                    Trace("interrupted roster " + string.Join(" ", Party.courier.roster.Select(id =>
                    {
                        Pawn a = Home.mapPawns.AllPawnsSpawned.FirstOrDefault(x => x.thingIDNumber == id)
                            ?? Find.WorldPawns.AllPawnsAlive.FirstOrDefault(x => x.thingIDNumber == id);
                        if (a == null) return $"{id}:missing";
                        return $"{id}:{a.kindDef.defName}:{a.Faction == Party.Faction}:{a.Spawned}:{a.Downed}:{a.MentalStateDef?.defName ?? "none"}:{a.IsPrisoner}";
                    })));
                }
                lastStage = Stage;
                tooFew = Stage == "Stopping" && Party.courier.reasonKey == "GroupChanged";
            }
            if (loaded && minTravel > 0 && Now - roadSaveTick < minTravel - 15)
                Require(Party != null && Party.courier.OnRoad && Couriers.Cargo(Party.courier) == body && body?.thingIDNumber == bodyId, "early arrival or lost freight");
            if (Party == null)
            {
                if (selector == "c08")
                {
                    // A cancelled trip never reached the fault: rebook the same boundary on a
                    // fresh visit, keeping the fault armed. Bounded so a real defect still fails.
                    if (!faulted && Ask != null && WarDead.BodyOf(Ask)?.Spawned == true && ++lostTrips <= 3)
                    {
                        Trace($"trip cancelled without {Boundary} fault, retry {lostTrips}/3");
                        traderId = partyId = -1;
                        attemptStart = Now;
                        lostLord = lastLordId;
                        lostForced = false;
                        carried = departed = booked = verifiedDebit = false;
                        lastStage = null;
                        return;
                    }
                    CheckFault(body);
                    return;
                }
                if (phase is "kin-stale" or "paid-stale")
                    Require(loaded && faulted && !departed && body?.Spawned == true && body.Map == Home && body.thingIDNumber == bodyId
                        && Demands.ColonySilver(Home) == funds && returned == WarDead.StatReturned, "stale exit paid or lost body");
                else if (selector == "c06")
                    Require(carried && body?.Spawned == true && body.thingIDNumber == bodyId && body.InnerPawn.thingIDNumber == pawnId
                        && Demands.ColonySilver(Home) == funds && !departed, "unsafe interrupted recovery");
                else if (upsetMoment == "lost-collector")
                    Require(upsetLost != null && !Couriers.Reserved(upsetLost) && carried && !departed && Ask?.asked == true && body?.Spawned == true
                        && body.Map == Home && body.thingIDNumber == bodyId && body.InnerPawn.thingIDNumber == pawnId
                        && Demands.ColonySilver(Home) == funds && returned == WarDead.StatReturned, "a lost collector left a fee or no body");
                else if (selector == "c05" || phase == "disposal") Require(faulted && Ask == null && WarDead.StatReturned == returned, "robbery settlement");
                else if (phase == "local-drop") Require(Home.listerThings.ThingsInGroup(ThingRequestGroup.Corpse).OfType<Corpse>().Any(c => c.thingIDNumber == bodyId && c.InnerPawn.thingIDNumber == pawnId), "local release");
                else if (phase is "back" or "profit-unloaded") Require(body?.Spawned == true && body.thingIDNumber == bodyId && body.InnerPawn.thingIDNumber == pawnId &&
                    body.Map == Home && body.holdingOwner == Home.spawnedThings && Home.spawnedThings.IndexOf(body) >= 0 && Ask?.asked == true, "return placement");
                else if (phase == "profit-delivered") Require(Ask == null && Receipts == receipts + 1 && WarDead.StatReturned == returned, "delivery replay");
                else if (tooFew && !departed && !loaded)
                {
                    Require(body?.Spawned == true && body.Map == Home && body.thingIDNumber == bodyId && Demands.ColonySilver(Home) == funds
                        && WarDead.StatReturned == returned, "a group too small to carry the body left a fee or no body");
                    Require(false, "SKIP the group lost too many people to carry the body");
                }
                else Require(carried && departed && Ask == null && WarDead.StatReturned == returned + 1 && (selector is not ("c07" or "suite") || redirectedHome && Town.Faction.loadID == requesterId), "missing single delivery");
                if (phase is "profit-delivered" or "profit-unloaded" || selector is "c01" or "suite")
                {
                    bool pay = selector is "c01" or "suite";
                    Require(!pay || rotVerified, "SKIP no positive rot sample");
                    Require(!Find.WorldPawns.AllPawnsAlive.Any(a => a.thingIDNumber == traderId && Couriers.Reserved(a)), "unreleased trader");
                    Trace($"payout calls={earnings} amount={paidProfit} net={netProfit}");
                    try { Require(earnings == (pay ? 1 : 0) && paidProfit == (pay ? Profit : 0) && Math.Abs(netProfit-paidProfit) < .02f, "home payment"); }
                    finally { StopObserving(); }
                }
                if (upsetMoment != "lost-collector" && (selector is "c01" or "c02" or "c04" or "suite" || suite && selector == "c03"))
                {
                    Require(Receipts == receipts + 1 && Comp.deeds.Count == deeds, "receipt count or personal deed");
                    Require(Town.Faction.PlayerGoodwill == goodwill, "home death goodwill");
                    float delta = Town.GetComponent<CompSettlementLife>().fame - townFame;
                    Require(Math.Abs(delta - (IsKin ? .14f : .08f)) < .0001f, "home fame " + delta);
                    Require(Demands.ColonySilver(Home) == funds - fee, "fee replay");
                }
                Trace("terminal confirmed");
                casesRan++;
                finished = true;
                return;
            }
            if (Stage == "Delivering" && !departed)
            {
                if (selector is "c01" or "c02" or "suite") CheckMovement(parked: false);
                Require(phase is not ("kin-stale" or "paid-stale"), "stale exit loaded or charged");
                Require(upsetMoment == null || upsetId >= 0 && upsetMoment != "lost-collector" && upsetReleased == (upsetMoment is "killed" or "downed"),
                    "departed without the staged upset, without its trader or with a lost guard");
                Require(!upsetReleased || !Party.courier.roster.Contains(upsetId) && Math.Abs(Party.strength - upsetPower) < .1f,
                    "a lost guard still counts " + Party.strength + "/" + upsetPower);
                Require(carried && Hold.Count == 1 && Hold[0] == body && body.InnerPawn.thingIDNumber == pawnId && body.holdingOwner == Hold, "exact loaded custody");
                Require((bool)Read(Load,"paid") == !IsKin && Demands.ColonySilver(Home) == funds - fee && Party.Tile == Home.Tile, "fee or departure");
                if (selector is "c01" or "suite")
                {
                    float paidIn = Comp.ExistingStateFor(Comp.FactionById(otherId)).treasury - treasury;
                    Require(Math.Abs(paidIn - fee) < .02f, $"treasury fee: {paidIn} came in, the fee is {fee}, booked at treasury {treasury}");
                    Require(!Party.CanTradeNow && WarDead.Matters(Now).Count(m => m.kind == MatterKind.WarDead && m.sortId == record) == 1, "loaded trading or duplicate matter");
                }
                if (selector is "c01" or "suite")
                {
                    Require(Party.silver == Profit, "wrong departure profit " + Party.silver);
                    ObservePayout();
                    ReservedTrader();
                }
                if (phase is "profit-delivered" or "profit-unloaded") Party.silver = 137;
                if (selector is "c01" or "suite")
                {
                    rotTick = Now;
                    rotStart = body.GetComp<CompRottable>().RotProgress;
                    rotExpected = 0;
                }
                departed = true;
                Trace("departed " + Snapshot());
                if (selector is "c07" or "suite")
                {
                    // Even a previous path failure must not survive the change in ownership.
                    ((List<int>)Read(Load,"failedTownIds")).Add(townId);
                    Town.SetFaction(Comp.FactionById(otherId));
                    Party.Retarget(null);
                    WorldParty.ForcePathBudgetSpent(30);
                    Couriers.BeforeMove(Party);
                    Require(Party.Destination == null && Couriers.MatterFor(Party,Now).due.Contains("route"), "deferred diversion still names a live leg");
                    captured = true;
                }
                if ((selector == "c05" || phase is "back" or "profit-unloaded" or "disposal") && !(Party.CargoValue == 0 && Party.silver == 0))
                    throw new FixtureSkip($"nonempty purse cargo={Party.CargoValue} silver={Party.silver}");
            }
            if (departed && !faulted && Stage == "Delivering" && (selector == "c05" || phase is "back" or "profit-unloaded" or "disposal")
                && Party.Tile != Home.Tile && !Find.WorldGrid.IsNeighbor(Party.Tile,Home.Tile) && Camps.TileOk(Party.Tile))
            {
                if (phase == "disposal") Block(true);
                PitchAndEncounter(phase != "disposal");
            }
            else if (selector is "c01" or "suite" && Stage == "Delivering" && !rotVerified && Now > rotTick && body.IsHashIntervalTick(250))
            {
                rotExpected += GenTemperature.RotRateAtTemperature(body.AmbientTemperature) * 250;
                if (rotExpected > 0)
                {
                    float change = body.GetComp<CompRottable>().RotProgress - rotStart;
                    Trace($"rot expected={rotExpected} observed={change}");
                    Require(Math.Abs(change - rotExpected) < .02f, "rot stopped or ticked twice");
                    rotVerified = true;
                }
            }
            if (captured && !loaded && Party.Destination is Settlement && Party.destinationId != townId && Stage == "Delivering")
            {
                diverted = true;
                Trace("diverted " + Snapshot());
            }
            if (recaptured && !redirectedHome && Stage == "Delivering" && Party.destinationId == townId)
            {
                Trace("recaptured " + Snapshot());
                captured = false;
                diverted = false;
                redirectedHome = true;
                Require(WarDead.AcceptsAt(Ask,Town), "wrong recapture owner");

            }
        }

        private static void PitchAndEncounter(bool escape)
        {
            WorldParty p = Party;
            Corpse body = WarDead.BodyOf(Ask);
            Settlement den = Find.WorldObjects.Settlements.First(s => s.Faction?.def.permanentEnemy == true);
            WorldParty Band(PlanetTile tile) => WorldParty.Launch(LWPartyDefOf.LW_WarBand,den.Faction,den,null,tile,
                b => { b.Tile = tile; b.mission = Camps.Camp; b.strength = 500; });
            WorldParty camp = Band(p.Tile);
            int before = Camps.StatAmbushed;
            try
            {
                Require(p.Tile != Home.Tile && !Camps.IsVictim(p,p.Faction) && !camp.Camping, "camp fixture");
                camp.campEngagedTick = Now;
                Require(!Camps.Victim(p,camp), "engaged camp attacked");
                camp.campEngagedTick = -1;
                float frequency = LivingWorldMod.Stored.banditCampFrequency;
                try
                {
                    LivingWorldMod.Stored.banditCampFrequency = 0f;
                    Require(!Camps.Victim(p,camp), "disabled camp attacked");
                }
                finally { LivingWorldMod.Stored.banditCampFrequency = frequency; }
                Camps.TestRoll = escape ? 1f : 0f;
                Camps.Begin(camp);
                Require(camp.Camping && camp.Tile == p.Tile && Camps.StatAmbushed == before + 1 && p.silver == 0 && camp.silver == 0,
                    "camp pitch missed zero-proceeds courier");
                faulted = true;
                Trace($"pitch tile={p.Tile} home={Home.Tile} escape={escape} purse={p.silver}");
                if (!escape) return;
                Require(Stage == "BringingBack" && Couriers.Cargo(p.courier) == body, "escape lost custody");
                // c05 can lose the body again before the next tick.
                CheckTripIcon("escape");
                p.StepForTest();
                Require(Camps.StatAmbushed == before + 1, "standing reroll");
                if (selector != "c05") return;
                // Pitch ahead, then advance the mover through its normal tile transition.
                PlanetTile next = (PlanetTile)Read(p,"nextTile");
                if (!(next.Valid && next != Home.Tile && Camps.TileOk(next)))
                    throw new FixtureSkip("no camp-ok return tile ahead of the first ambush");
                camp.Destroy();
                camp = Band(next);
                Camps.Begin(camp);
                Require(camp.Camping && camp.Tile == next && Camps.StatAmbushed == before + 1, "early ambush");
                p.silver = 67;
                p.cargo[0] = 4;
                Camps.TestRoll = 0f;
                for (int i = 0; p.Tile != next && i < 35000; i++) p.StepForTest(false);
                Require(p.Tile == next && Camps.StatAmbushed == before + 2 && camp.silver == 67 && camp.cargo[0] == 4 &&
                    p.silver == 0 && p.cargo[0] == 0 && body.Destroyed && !Camps.Victim(p,camp) &&
                    Demands.ColonySilver(Home) == funds - fee, "tile-entry loot, refund or second roll");
                string text = Find.LetterStack.LettersListForReading.Concat(Queue).OfType<ChoiceLetter>()
                    .Single(l => l.def == LetterDefOf.NegativeEvent && l.Text.ToString().Contains(p.courier.name)).Text.ToString();
                Require(text.Contains(p.courier.townName) && text.Contains("back to"), "wrong return loss " + text);
                Trace($"entry tile={p.Tile} robbed once, goods=4 purse=67");
            }
            finally { Camps.TestRoll = null; if (!camp.Destroyed) camp.Destroy(); }
        }

        private static readonly string[] boundaries = { "transfer-out", "transfer-in", "grab", "silver-short", "silver-throw", "destroy-inner", "destroy-after", "dismissal", "registration", "kin-spawn", "kin-lord" };
        private static int boundary, attemptStart;
        // A booked trip can be cancelled locally when its visit departs without a certified claim
        // (the lord is removed before every exit is counted). Retry the same boundary on a fresh
        // visit; the fault must still fire and be asserted. -livingworld-courier-lost stages one
        // such cancellation on destroy-after.
        private static int lostTrips;
        private static bool tooFew;
        private static bool lostStaged;
        private static bool toilStaged, stagedToil;
        private static string toilMoment;
        private static bool reloadStaged, reissueSwitched;
        private static string reloadMoment;
        // -livingworld-courier-upset=walk|carry|gathering|collector|killed|downed|lost-collector runs c04's trip with an upset or lost member.
        private static string upsetMoment;
        private static int upsetId = -1;
        private static Pawn upsetLost;
        private static bool upsetReleased;
        private static float upsetPower;
        private static int bookedJobId = -1;
        private static int lastLordId = -1, lostLord = -1;
        private static bool lostForced;
        private static bool? savedRandomMentalStates;
        private static string Boundary => boundaries[boundary];
        private static int splitAmount;
        private static bool verifiedDebit;
        private static readonly List<int> hiddenSilver = new();

        private static int kinSpawns;
        // What the kin-spawn hook saw: every call, and the requester's people among them. Kin that walked in unseen mean a silent hook.
        private static int kinHookCalls, kinSeen, silentHooks;
        private static int[] interruptedPair;
        private static void LordFault(Lord __result)
        {
            if (__result?.LordJob is not LordJob_KinCollection job || job.partyId != partyId) return;
            interruptedPair = __result.ownedPawns.Select(a => a.thingIDNumber).ToArray();
            faulted = interruptedPair.Length == 2 && Home.lordManager.lords.Contains(__result);
            throw new InvalidOperationException("test registered kin lord");
        }
        private static void RegistrationFault(WorldParty __instance)
        {
            if (__instance.recordId != record || Read(__instance,"courier") == null) return;
            faulted = !Confirm(later);
            throw new InvalidOperationException("test registration after add");
        }
        // The visit is dismissed while its merchant has no job, which the game's own order to end all jobs passes over. Then the booking fails.
        private static void BeforeDismissal(Lord lord)
        {
            if (!faulted && Trader is Pawn trader && trader.GetLord() == lord && trader.jobs.jobQueue.Any(j => j.job.def == LWCourierDefOf.LW_CourierPickup))
                trader.jobs.EndCurrentJob(JobCondition.InterruptForced,startNewJob:false);
        }
        private static void DismissalFault(Lord lord)
        {
            if (faulted || Trader is not Pawn trader || trader.GetLord() != lord || !trader.jobs.jobQueue.Any(j => j.job.def == LWCourierDefOf.LW_CourierPickup)) return;
            faulted = true;
            throw new InvalidOperationException("test dismissal of a merchant without a job");
        }
        private static void KinSpawnFault(Thing newThing)
        {
            kinHookCalls++;
            if (newThing is not Pawn pawn || pawn.Faction?.loadID != requesterId) return;
            kinSeen++;
            if (Stage == "Approaching" && ++kinSpawns == 2)
            {
                faulted = true;
                throw new InvalidOperationException("test second kin spawn");
            }
        }

        private static void AfterSplit(Thing __instance, Thing __result)
        {
            if (faulted || __instance.thingIDNumber != bodyId || __instance != __result || __instance.Spawned || __instance.holdingOwner != null) return;
            faulted = true;
            throw new InvalidOperationException("test grab detached");
        }
        private static void BeforeDestroy(Thing __instance, out int __state) => __state = __instance.stackCount;
        private static void AfterDestroy(Thing __instance, int __state)
        {
            if (faulted || !__instance.Destroyed) return;
            if (Boundary == "destroy-after" && __instance.thingIDNumber == bodyId)
            {
                faulted = true;
                throw new InvalidOperationException("test consumed");
            }
            if (!Boundary.StartsWith("silver") || __instance.def != ThingDefOf.Silver || Stage != "Gathering" || Read(Load,"debitAttempted") is not true) return;
            faulted = true;
            splitAmount = __state;
            treasury = Comp.ExistingStateFor(Comp.FactionById(otherId)).treasury;
            if (Boundary == "silver-throw") throw new InvalidOperationException("test silver");
            foreach (Thing t in Home.listerThings.ThingsOfDef(ThingDefOf.Silver))
                if (!t.IsForbidden(Faction.OfPlayer))
                {
                    hiddenSilver.Add(t.thingIDNumber);
                    t.SetForbidden(true,false);
                }
        }
        private static void RestoreSilver()
        {
            foreach (Thing t in Home.listerThings.ThingsOfDef(ThingDefOf.Silver))
                if (hiddenSilver.Contains(t.thingIDNumber)) t.SetForbidden(false,false);
            hiddenSilver.Clear();
        }
        private static bool ExpectedFault(string text) =>
            !(text.StartsWith("[LivingWorld] war dead return consumption:") && (text.Contains("test inner cleared") || text.Contains("test consumed")))
            && !(text.StartsWith("[LivingWorld] collecting silver:") && text.Contains("test silver"));

        // The full overload, not the one-line one the mod calls: the JIT may inline that into its caller, and an inlined method skips its prefix.
        private static MethodInfo KinSpawnTarget => AccessTools.DeclaredMethod(typeof(GenSpawn),nameof(GenSpawn.Spawn),
            new[] {typeof(Thing),typeof(IntVec3),typeof(Map),typeof(Rot4),typeof(WipeMode),typeof(bool),typeof(bool)});

        /// <summary>Names a kin trip that ran to its end without the test's hook seeing its people. The first one is counted and the
        /// boundary runs again; a second one, or a hook that saw them and did not throw, fails in <see cref="CheckFault"/>.</summary>
        private static bool SilentHook(Corpse body)
        {
            if (Boundary != "kin-spawn") return false;
            int prefixes = Harmony.GetPatchInfo(KinSpawnTarget)?.Prefixes.Count(p => p.owner == observers?.Id) ?? 0;
            bool silent = !faulted && kinSeen == 0 && departed && body == null;
            if (silent) silentHooks++;
            Trace($"{(silent ? "SILENT HOOK " : "")}kin-spawn attempt={(silent ? silentHooks : silentHooks + 1)}/2 fired={faulted} prefixes={prefixes} calls={kinHookCalls} kin={kinSeen} approaching={kinSpawns} silent={silentHooks}");
            kinHookCalls = kinSeen = kinSpawns = 0;
            return silent && silentHooks == 1;
        }

        private static void ArmFault(Corpse body)
        {
            // A random social fight can down an escort or hold the group back before
            // the target fault. Keep the paid visit stable until CheckFault's finally.
            if (!IsKin)
            {
                savedRandomMentalStates = DebugSettings.enableRandomMentalStates;
                DebugSettings.enableRandomMentalStates = false;
            }
            if (Boundary is "transfer-out" or "transfer-in") return;
            observers = new Harmony(LivingWorldStartup.HarmonyId + ".courierfault");
            if (Boundary == "kin-lord")
            {
                observers.Patch(AccessTools.Method(typeof(LordMaker),nameof(LordMaker.MakeNewLord)),
                    postfix:new HarmonyMethod(typeof(CourierChecks),nameof(LordFault)));
                return;
            }
            if (Boundary == "kin-spawn")
            {
                observers.Patch(KinSpawnTarget, prefix:new HarmonyMethod(typeof(CourierChecks),nameof(KinSpawnFault)));
                return;
            }
            if (Boundary.StartsWith("destroy") || Boundary == "silver-throw")
                observers.Patch(AccessTools.Method(typeof(Log),nameof(Log.ErrorOnce)),prefix: new HarmonyMethod(typeof(CourierChecks),nameof(ExpectedFault)));
            if (Boundary == "destroy-inner")
            {
                ThingOwner owner = body.GetDirectlyHeldThings();
                void LostInner()
                {
                    owner.OnContentsChanged -= LostInner;
                    if (body.Destroyed || body.InnerPawn != null) return;
                    faulted = true;
                    throw new InvalidOperationException("test inner cleared");
                }
                owner.OnContentsChanged += LostInner;
                return;
            }
            bool grab = Boundary == "grab";
            observers.Patch(AccessTools.DeclaredMethod(typeof(Thing),grab ? nameof(Thing.SplitOff) : nameof(Thing.Destroy)),
                prefix: grab ? null : new HarmonyMethod(typeof(CourierChecks),nameof(BeforeDestroy)),
                postfix: new HarmonyMethod(typeof(CourierChecks),grab ? nameof(AfterSplit) : nameof(AfterDestroy)));
        }
        // Staged stacks stay unforbidden and below the fee so the debit runs short; a failed
        // staging destroys them and restores the pre-existing forbidden flags.
        private static void StageSilver(Corpse body)
        {
            var hidden = new List<Thing>();
            foreach (Thing t in Home.listerThings.ThingsOfDef(ThingDefOf.Silver).ToArray())
                if (!t.IsForbidden(Faction.OfPlayer)) { hidden.Add(t); t.SetForbidden(true,false); }
            int stack = Math.Max(1, Math.Min(22, fee - 1));
            var staged = new List<Thing>();
            try
            {
                for (int i = 0; i < 5; i++)
                {
                    if (!CellFinder.TryRandomClosewalkCellNear(body.Position, Home, 10, out IntVec3 cell, x => x.GetFirstItem(Home) == null))
                        throw new FixtureSkip("no free cell to stage silver");
                    Thing t = ThingMaker.MakeThing(ThingDefOf.Silver);
                    t.stackCount = stack;
                    GenSpawn.Spawn(t, cell, Home);
                    t.SetForbidden(false,false);
                    staged.Add(t);
                }
            }
            catch
            {
                foreach (Thing s in staged) if (!s.Destroyed) s.Destroy();
                foreach (Thing t in hidden) if (!t.Destroyed) t.SetForbidden(false,false);
                throw;
            }
        }

        private static void CheckFault(Corpse body)
        {
            if (SilentHook(body))
            {
                StopObserving();
                NextAttempt(body);
                return;
            }
            try
            {
                RestoreSilver();
                Require(faulted, "fault did not fire " + Boundary);
                if (Boundary.StartsWith("destroy"))
                    Require(departed && Ask == null && WarDead.StatReturned == returned + 1 && Receipts == receipts + 1 &&
                        Demands.ColonySilver(Home) == funds - fee, "destruction retry " + Boundary + $" returns={WarDead.StatReturned - returned} receipts={Receipts - receipts} silver={funds - Demands.ColonySilver(Home)}");
                else
                {
                    bool debit = Boundary.StartsWith("silver");
                    Require(!debit || verifiedDebit && splitAmount > 0 && splitAmount < fee, "fixture did not split fee");
                    Require(!departed && (carried || Boundary is "grab" or "dismissal" || IsKin) && body?.Spawned == true && body.Map == Home && body.thingIDNumber == bodyId
                        && body.InnerPawn.thingIDNumber == pawnId && Demands.ColonySilver(Home) == funds - (debit ? splitAmount : 0), "unsafe recovery " + Boundary);
                }
                if (Boundary == "kin-lord")
                    Require(!Home.lordManager.lords.Any(l => l.LordJob is LordJob_KinCollection) &&
                        interruptedPair.All(id => Home.mapPawns.AllPawnsSpawned.Any(a => a.thingIDNumber == id && a.GetLord()?.LordJob is LordJob_ExitMapBest)
                            || Find.WorldPawns.AllPawnsAlive.Any(a => a.thingIDNumber == id)), "orphan kin lord or members");
                Trace("verified " + Boundary);
            }
            finally { StopObserving(); }
            if (++boundary == boundaries.Length) { casesRan++; finished = true; return; }
            NextAttempt(body);
        }

        private static void NextAttempt(Corpse body)
        {
            if (body == null)
            {
                record = MakeAsk(Town).id;
                body = WarDead.BodyOf(Ask);
                body.SetForbidden(false,false);
                bodyId = body.thingIDNumber;
                pawnId = body.InnerPawn.thingIDNumber;
            }
            if (Boundary.StartsWith("silver") || Boundary.StartsWith("destroy")) StageSilver(body);
            returned = WarDead.StatReturned;
            traderId = -1;
            partyId = -1;
            attemptStart = Now;
            lostTrips = 0;
            carried = departed = booked = faulted = verifiedDebit = false;
        }

        private static Harmony fault;
        private static int blocked;
        private static void Block(bool destruction)
        {
            fault = new Harmony(LivingWorldStartup.HarmonyId + ".couriertest");
            MethodInfo target = destruction ? AccessTools.DeclaredMethod(typeof(Corpse), nameof(Corpse.Destroy))
                : AccessTools.Method(typeof(GenDrop), nameof(GenDrop.TryDropSpawn));
            fault.Patch(target, prefix: new HarmonyMethod(typeof(CourierChecks), destruction ? nameof(PreventDestroy) : nameof(PreventDrop)));
        }

        private static bool PreventDrop(Thing thing) => Allow(thing);
        private static bool PreventDestroy(Corpse __instance) => Allow(__instance);
        private static bool Allow(Thing t)
        {
            if (t.thingIDNumber != bodyId) return true;
            blocked++;
            return false;
        }
        private static void Unblock()
        {
            if (fault == null) return;
            try { Require(blocked > 0, "fault never fired"); }
            finally
            {
                fault.UnpatchAll(fault.Id);
                fault = null;
            }
        }

        private static readonly List<(int party, int body, int pawn)> closedMaps = new();

        // Exercise vanilla destruction order as well as the isolated callback cases. The
        // temporary map and its generator are gone before the immediate halfway save.
        private static void CloseExtraHome(bool abandon)
        {
            var neighbours = new List<PlanetTile>();
            Home.Tile.Layer.GetTileNeighbors(Home.Tile.tileId,neighbours);
            var parent = (Settlement)WorldObjectMaker.MakeWorldObject(Home.Parent.def);
            parent.Tile = neighbours.First(t => !Find.World.Impassable(t) && !Find.WorldObjects.AnyWorldObjectAt(t));
            parent.SetFaction(Faction.OfPlayer);
            parent.Name = "Collection test";
            Find.WorldObjects.Add(parent);
            var map = MapGenerator.GenerateMap(new IntVec3(80,1,80),parent,new MapGeneratorDef { genSteps = new List<GenStepDef>() },
                extraInitBeforeContentGen:m => { foreach (var cell in m.AllCells) m.terrainGrid.SetTerrain(cell,TerrainDefOf.Soil); });
            LongEventDrain.Drain("courier"); // v0.4 s13 round2: the burst has no frames; pump what the map queued
            var r = MakeAsk(Town);
            WorldParty p = LoadedParty(r,ReturnMode.Courier);
            var c = p.courier;
            Corpse extra = Couriers.Cargo(c);
            var actor = PawnGenerator.GeneratePawn(new PawnGenerationRequest(Trader.kindDef,p.Faction,forceGenerateNewPawn:true,canGeneratePawnRelations:false));
            GenSpawn.Spawn(actor,map.Center,map);
            p.Tile = map.Tile;
            p.Retarget(null);
            c.stage = TripStage.Collecting;
            c.paid = c.lordEnded = false;
            c.mapId = map.uniqueID;
            c.mapParentId = parent.ID;
            c.homeTile = map.Tile;
            c.pickupCell = map.Center;
            c.roster.Add(c.collectorId = actor.thingIDNumber);
            Couriers.Track(p);
            Require(map.IsPlayerHome && c.contents.TryTransferToContainer(extra,actor.carryTracker.innerContainer,false)
                && actor.carryTracker.CarriedThing == extra, "extra home carry");
            if (abandon) parent.Abandon(false);
            else CloseWithLoosePickup(map);
            Require(!Find.Maps.Contains(map) && parent.Spawned != abandon && c.cleanup == CleanupAction.ReleaseLocal &&
                Couriers.Cargo(c) == extra && actor.carryTracker.CarriedThing == null, "lost body in vanilla map removal");
            closedMaps.Add((p.ID,extra.thingIDNumber,r.pawn.thingIDNumber));
            if (abandon) WarDead.End(r,WarDeadEnd.Off); // Free one ask slot. The hold must survive even without the record.
            Trace($"closed map={map.uniqueID} abandoned={abandon} party={p.ID} body={extra.thingIDNumber}/{r.pawn.thingIDNumber}");
            if (parent.Spawned) parent.Destroy();
        }

        private static void CloseWithLoosePickup(Map map)
        {
            WorldParty BoundForMap()
            {
                WorldParty p = LoadedParty(MakeAsk(Town),ReturnMode.Courier);
                var c = p.courier;
                c.mapId = map.uniqueID;
                c.mapParentId = map.Parent.ID;
                c.homeTile = map.Tile;
                c.mapName = map.Parent.Label;
                return p;
            }
            WorldParty road = BoundForMap();
            var trip = road.courier;
            Corpse freight = Couriers.Cargo(trip);
            Couriers.BringBack(road);
            Require(road.Tile != map.Tile && trip.stage == TripStage.BringingBack && Couriers.BeforeMove(road), "SKIP no return leg");

            WorldParty local = BoundForMap();
            local.Tile = map.Tile;
            local.Retarget(null);
            var pickup = local.courier;
            pickup.stage = TripStage.Collecting;
            pickup.paid = pickup.lordEnded = false;
            pickup.pickupCell = map.Center;
            Corpse loose = Couriers.Cargo(pickup);
            Require(pickup.contents.TryDrop(loose,map.Center,map,ThingPlaceMode.Direct,out _) && loose.Map == map, "SKIP loose pickup");
            var grid = map.Center.GetThingList(map);
            var region = map.Center.GetRegion(map).ListerThings;
            Require(region.Contains(loose), "SKIP no pickup region");
            bool fired = false;
            void Interrupt(Thing thing)
            {
                if (fired || thing != loose) return;
                fired = loose.Spawned && grid.Contains(loose) && map.listerThings.Contains(loose) && loose.holdingOwner == map.spawnedThings;
                throw new InvalidOperationException("test region removal before map detachment");
            }
            var prior = region.thingListChangedCallbacks;
            region.thingListChangedCallbacks ??= new ThingListChangedCallbacks();
            region.thingListChangedCallbacks.onThingRemoved += Interrupt;
            int ended = WarDead.StatEnded, deliveries = WarDead.StatReturned;
            try { Current.Game.DeinitAndRemoveMap(map,notifyPlayer:false); }
            finally
            {
                region.thingListChangedCallbacks.onThingRemoved -= Interrupt;
                region.thingListChangedCallbacks = prior;
            }
            Require(fired, "missed region removal");
            Couriers.DestinationLost(road); // late notification must not repeat the loss
            int losses = Find.LetterStack.LettersListForReading.Concat(Queue).OfType<ChoiceLetter>()
                .Count(l => l.def == LetterDefOf.NegativeEvent && l.Text.ToString().Contains(trip.name) && l.Text.ToString().Contains(trip.mapName));
            Trace($"region fault fired hold={pickup.contents.Count} corpse={pickup.corpseId}/{pickup.pawnId} return={trip.cleanup} letters={losses}");
            bool held = Couriers.Cargo(pickup) == loose && pickup.cleanup == CleanupAction.ReleaseLocal && !grid.Contains(loose);
            bool lost = trip.cleanup == CleanupAction.Retire && trip.resultSent && losses == 1 && freight.Destroyed && trip.contents.Count == 0 &&
                WarDead.StatEnded == ended + 1 && WarDead.StatReturned == deliveries && Comp.warDead.All(r => r.id != road.recordId);
            Require(held && lost, $"map closure secured loose pickup={held}, single return loss={lost}");
            closedMaps.Add((local.ID,pickup.corpseId,pickup.pawnId));
            road.Disband();
            Require(!Couriers.Trips.Contains(road), "stranded return booking");
        }

        private static void InterruptCarry(Corpse body)
        {
            Map map = Home;
            if (phase == "attach")
            {
                void ThrowAfterOwnerAdd()
                {
                    if (body.holdingOwner != map.spawnedThings || !body.Spawned || map.listerThings.Contains(body)) return;
                    faulted = true;
                    throw new InvalidOperationException("test map attachment");
                }
                // Place straight from the hand, with no scheduled retry between the fault and save.
                map.spawnedThings.OnContentsChanged += ThrowAfterOwnerAdd;
                try { LivingWorldMod.PrepareForRemoval(); }
                finally { map.spawnedThings.OnContentsChanged -= ThrowAfterOwnerAdd; }
                Require(faulted && !Comp.preparedForRemoval, "missed map attachment");
                CloseExtraHome(true);
                CloseExtraHome(false);
            }
            else
            {
                // Both possible states at the Deinit prefix. Keep the fixture map to supply a receiver after reload.
                try
                {
                    if (phase == "abandon") map.Parent.SetFaction(null);
                    Require(map.IsPlayerHome == (phase == "closing"), "wrong deinit precondition");
                    Couriers.MapRemoving(map);
                    faulted = true;
                }
                finally { if (phase == "abandon") map.Parent.SetFaction(Faction.OfPlayer); }
            }
            Require(Party != null && Stage == "Stopping" && Couriers.Cargo(Party.courier) == body &&
                !map.listerThings.Contains(body) && map.spawnedThings.IndexOf(body) < 0 && !body.Spawned,
                "missing durable hold after " + phase + " " + Snapshot());
        }

        private static void CheckMovement(bool parked)
        {
            var p = Party;
            var snapshot = new MovementOverlay();
            snapshot.Collect(p.Tile.Layer, false, true);
            int i = snapshot.IndexOf(p, false);
            Require(i >= 0 && snapshot.Entries[i].Kind == (IsKin ? MovementKind.Visitors : MovementKind.Merchants)
                && snapshot.Entries[i].Status == (parked ? MovementStatus.Holding : MovementStatus.Outbound)
                && snapshot.Entries[i].Destination == (parked ? PlanetTile.Invalid : Town.Tile), "courier movement row");
            Require(!p.NeedsRecovery && !p.AvailableMerchant && p.GetDirectlyHeldThings() != Hold, "courier treated as stock");
        }

        // A teacher can return by caravan without a home. Neither courier blocker may end that trip.
        private static void CheckCourierBlockers(Corpse body)
        {
            Map map = Home;
            WorldParty delivery = Party;
            var working = AccessTools.StaticFieldRefAccess<HashSet<WorldParty>>(typeof(Couriers), "working");
            var owner = AccessTools.Field(typeof(WorldObject), "factionInt");
            Faction faction = map.Parent.Faction;
            var live = AccessTools.StaticFieldRefAccess<List<Message>>(typeof(Messages), "liveMessages");
            var savedMessages = live.ToArray();
            int revision = LivingWorldMod.RemovalRevision;
            string kind = LWPartyDefOf.LW_Envoy.defName;
            bool counted = WorldParty.StatLaunchedBy.TryGetValue(kind, out int launched);
            Pawn teacher = TestPeople.New(PawnKindDefOf.Colonist, Faction.OfPlayer);
            WorldParty trip = null;
            try
            {
                trip = WorldParty.Launch(LWPartyDefOf.LW_Envoy, Faction.OfPlayer, (Settlement)map.Parent, Town);
                trip.mission = (byte)EnvoyMission.PlayerTeach;
                Require(trip.Board(teacher) && trip.NeedsRecovery && !trip.BlocksPreparation, "teacher could not travel");
                void Refused(string why)
                {
                    live.Clear();
                    LivingWorldMod.PrepareForRemoval();
                    Require(!Comp.preparedForRemoval && LivingWorldMod.RemovalRevision == revision
                        && trip.Spawned && trip.phase == PartyPhase.Outbound && trip.Passengers.Contains(teacher)
                        && delivery.Spawned && Couriers.Cargo(delivery.courier) == body
                        && live.Any(m => m.text == "LW_Courier_RemovalPending".Translate().Resolve()), "late courier refusal: " + why);
                }

                Require(working.Add(delivery), "courier already busy");
                try { Refused("busy"); }
                finally { working.Remove(delivery); }
                owner.SetValue(map.Parent, null);
                Require(!Find.Maps.Any(m => m.IsPlayerHome), "courier still has a receiver");
                Refused("no home");
            }
            finally
            {
                owner.SetValue(map.Parent, faction);
                Caravan caravan = teacher.GetCaravan();
                if (!teacher.Spawned) teacher.holdingOwner?.Remove(teacher);
                if (caravan is { Destroyed: false } && caravan.PawnsListForReading.Count == 0) caravan.Destroy();
                if (trip is { Destroyed: false }) trip.Disband();
                if (!teacher.Destroyed) teacher.Destroy();
                if (Find.WorldPawns.Contains(teacher)) Find.WorldPawns.RemovePawn(teacher);
                if (!teacher.Discarded) teacher.Discard(silentlyRemoveReferences: true);
                if (counted) WorldParty.StatLaunchedBy[kind] = launched;
                else WorldParty.StatLaunchedBy.Remove(kind);
                live.Clear();
                live.AddRange(savedMessages);
            }
        }

        private static void PreventRemoval(Corpse body)
        {
            Map map = Home;
            int count = WorldParty.All.Count;
            var live = AccessTools.StaticFieldRefAccess<List<Message>>(typeof(Messages), "liveMessages");
            var savedMessages = live.ToArray();
            try
            {
                if (phase is "no-home" or "closing" or "abandon" or "attach") map.Parent.SetFaction(null);
                else Block(false);
                Require(phase != "no-home" || !map.IsPlayerHome, "SKIP no-home fixture");
                live.Clear();
                LivingWorldMod.PrepareForRemoval();
                Require(!Comp.preparedForRemoval && WorldParty.All.Count == count && Hold.Count == 1 && Hold[0] == body && body.holdingOwner == Hold, "preparation lost custody");
                if (phase == "drop")
                    Require(live.Any(m => m.text == "LW_Settings_TransfersFinal".Translate().Resolve()), "no warning after failed placement");
            }
            finally
            {
                live.Clear();
                live.AddRange(savedMessages);
                if (phase is "no-home" or "closing" or "abandon" or "attach") map.Parent.SetFaction(Faction.OfPlayer);
                Unblock();
            }
        }

        private static void Removal()
        {
            Corpse body = WarDead.BodyOf(Ask);
            Require(body?.thingIDNumber == bodyId, "missing pre-removal body");
            if (phase == "attach")
            {
                Require(closedMaps.Count == 3, "missed vanilla closure");
                foreach (var id in closedMaps)
                {
                    var owner = Couriers.Trips.Single(v => v.courier.contents.Any(b => b.thingIDNumber == id.body));
                    Require(owner.ID == id.party && owner.courier.cleanup == CleanupAction.ReleaseLocal && Couriers.Cargo(owner.courier) is Corpse saved &&
                        saved.thingIDNumber == id.body && saved.InnerPawn.thingIDNumber == id.pawn, "missing closed-map body after reload");
                    Trace($"reloaded one hold party={id.party} corpse={id.body}/{id.pawn}");
                }
            }
            if (suite || phase == "no-home") CheckCourierBlockers(body);
            if (phase is "drop" or "no-home" or "closing" or "abandon" or "attach") PreventRemoval(body);
            var control = MakeAsk(Town);
            Corpse buried = WarDead.BodyOf(control);
            IntVec3 site = Home.AllCells.First(cell => cell.Standable(Home) && cell.GetThingList(Home).Count == 0 && !cell.Fogged(Home));
            var grave = (Building_Grave)GenSpawn.Spawn(ThingDefOf.Grave,site,Home);
            buried.DeSpawn();
            Require(grave.GetDirectlyHeldThings().TryAdd(buried,false) && grave.Corpse == buried &&
                !Couriers.TryQuote(control.id,control.corpseId,Home.Parent.ID,-1,out _,out _), "grave setup or buried offer");
            LivingWorldMod.PrepareForRemoval();
            foreach (var id in closedMaps)
                Require(Home.listerThings.ThingsInGroup(ThingRequestGroup.Corpse).OfType<Corpse>()
                    .Count(b => b.thingIDNumber == id.body && b.InnerPawn.thingIDNumber == id.pawn) == 1, "administrative recovery");
            Require(grave.Corpse == buried && !buried.Destroyed && buried.ParentHolder == grave, "removed unrelated burial");
            Require(Comp.preparedForRemoval && WorldParty.All.Count == 0 && body.Spawned && body.Map == Home && body.InnerPawn.thingIDNumber == pawnId, "removal custody");
            Require(!Home.lordManager.lords.Any(l => l.LordJob.GetType().Name == "LordJob_KinCollection") && !Home.mapPawns.AllPawnsSpawned.Any(p => p.CurJob?.def.defName == "LW_CourierPickup"
                || p.jobs?.jobQueue.Any(q => q.job?.def.defName == "LW_CourierPickup") == true), "removal jobs");
            Purge();
            GameDataSaveLoader.SaveGame("CourierPrepared");
            casesRan++;
            finished = true;
        }

        private static void Begin(bool loaded)
        {
            if (loaded) reloads++;
            bridgeHook |= AutoTest.Hourly.Any(a => a.Method.DeclaringType == typeof(BridgeChecks));
            observing = WarDead.Armed = true;
            LivingWorldSettings s = LivingWorldMod.Settings;
            Report($"begin loaded={loaded} traffic={s.worldTraffic} visitors={s.npcVisitors} marchHours={s.warBandMaxHours}/{s.merchantMaxHours} " +
                $"bridgeHook={bridgeHook} hourlySupport=food100%,moodFloor70% pendingRaidPawns={pending.Count}");
            foreach (Map map in Find.Maps)
                foreach (Pawn p in map.mapPawns.AllPawnsSpawned) Spawned(p);
            Sample();
        }

        private static void Injection(MethodBase __originalMethod)
        {
            switch (__originalMethod.Name)
            {
                case "Hourly": injectedHourly++; break;
                case "FireAgain": injectedAgain++; break;
                case "FireRaid": injectedRaid++; break;
            }
        }

        // Walk-ins have already spawned. Observe them before lord creation can swap out the sole raider.
        // For pods keep the IDs until a member actually lands, even across a reload.
        private static void RaidStarting(IncidentParms parms, List<Pawn> pawns)
        {
            if (!observing || loss >= 0 || parms.target is not Map { IsPlayerHome: true } map ||
                parms.faction?.HostileTo(Faction.OfPlayer) != true || pawns.NullOrEmpty()) return;
            var raid = new Raid(Now, parms.faction.loadID, map.uniqueID, pawns[0].thingIDNumber);
            if (landed.Contains(raid)) return;
            foreach (Pawn p in pawns) pending[p.thingIDNumber] = raid;
            foreach (Pawn p in pawns) Spawned(p);
        }

        private static void Spawned(Pawn __instance)
        {
            Pawn p = __instance;
            if (!observing || loss >= 0 || !pending.TryGetValue(p.thingIDNumber, out Raid raid) || !p.Spawned ||
                p.Map?.IsPlayerHome != true || p.Map.uniqueID != raid.Map || p.Faction?.loadID != raid.Faction || !landed.Add(raid)) return;
            Report($"landed start={raid.Start} faction={raid.Faction} map={raid.Map} first={raid.First} spawned={p.thingIDNumber} cell={p.Position}");
            foreach (int id in pending.Where(pair => pair.Value == raid).Select(pair => pair.Key).ToList()) pending.Remove(id);
        }

        private static void Asked(WarDeadRecord r)
        {
            if (r.asked) Sample();
        }

        private static void Arrived(Lord lord, Map map)
        {
            if (observing && lord?.LordJob is LordJob_TradeWithColony && map?.IsPlayerHome == true) Sample();
        }

        private static void GameOver(GameEnder __instance)
        {
            if (!observing || loss >= 0 || !__instance.gameEnding) return;
            loss = Now;
            Report("wipe, exposure ended");
        }

        private static void Hourly()
        {
            if (loss >= 0) return;
            if (Find.AnyPlayerHomeMap is Map map)
                foreach (Pawn p in map.mapPawns.FreeColonistsSpawned)
                {
                    if (p.needs?.food != null) p.needs.food.CurLevelPercentage = 1f;
                    if (p.needs?.mood != null) p.needs.mood.CurLevel = Math.Max(0.7f, p.needs.mood.CurLevel);
                    support++;
                }
            Sample();
        }

        private static void Sample()
        {
            if (!observing || loss >= 0) return;
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            foreach (Figure f in comp.figures) figures.Add(f.id);
            foreach (Quest q in Find.QuestManager.QuestsListForReading)
            {
                if (q.root?.defName != "TradeRequest") continue;
                if (q.State == QuestState.NotYetAccepted) offers.Add(q.id);
                if (q.State == QuestState.Ongoing) active.Add(q.id);
            }
            foreach (Map map in Find.Maps)
                if (map.IsPlayerHome)
                    foreach (Lord lord in map.lordManager.lords)
                        if (lord.LordJob is LordJob_TradeWithColony && TraderCaravanUtility.FindTrader(lord)?.Spawned == true)
                            visits.Add(lord.loadID);
            foreach (WarDeadRecord r in comp.warDead)
                if (r.asked) Observe(r, comp.FactionById(r.factionId));
        }

        private static bool HasMember(Faction f) => f.def.basicMemberKind?.RaceProps?.Humanlike ??
            f.def.pawnGroupMakers?.Any(m => m.kindDef == PawnGroupKindDefOf.Settlement && m.options.Any(o => o.kind.RaceProps.Humanlike)) == true;

        private static bool Peace(Faction a, Faction b) => a != null && b != null && !a.HostileTo(b) && !b.HostileTo(a);

        private static bool TradesSilverCaravans(Faction f) =>
            f.def.caravanTraderKinds?.Any(k => k.tradeCurrency == TradeCurrency.Silver && k.permitRequiredForTrading == null) == true;

        // Each fixture rebuilds its own carrier and requester, so every neutralizing edit is
        // remembered and undone when its case ends or skips: no case hands a mutated world to the next.
        private static readonly List<(int a, int b, FactionRelationKind kind, int goodwill)> relationEdits = new();

        private static void Neutralize(Faction a, Faction b)
        {
            foreach (var pair in new[] { (a, b), (b, a) })
            {
                var relation = pair.Item1.RelationWith(pair.Item2);
                if (!relationEdits.Any(e => e.a == pair.Item1.loadID && e.b == pair.Item2.loadID))
                    relationEdits.Add((pair.Item1.loadID, pair.Item2.loadID, relation.kind, relation.baseGoodwill));
                relation.kind = FactionRelationKind.Neutral;
                relation.baseGoodwill = 0;
            }
        }

        /// <summary>A relation written directly is news to the maps: a real caravan of that people may stand on one, and the
        /// colonists would flee from a threat the target cache does not know (an error of the game).</summary>
        private static void TellMaps(IEnumerable<Faction> changed)
        {
            foreach (Faction f in changed)
                if (f != null && f != Faction.OfPlayer)
                    foreach (Map map in Find.Maps) map.attackTargetsCache.Notify_FactionHostilityChanged(f, Faction.OfPlayer);
        }

        private static void RestoreRelations()
        {
            foreach (var (a, b, kind, goodwill) in relationEdits)
            {
                Faction af = a == Faction.OfPlayer.loadID ? Faction.OfPlayer : Comp.FactionById(a);
                Faction bf = b == Faction.OfPlayer.loadID ? Faction.OfPlayer : Comp.FactionById(b);
                if (af != null && bf != null)
                {
                    var relation = af.RelationWith(bf);
                    relation.kind = kind;
                    relation.baseGoodwill = goodwill;
                }
            }
            TellMaps(relationEdits.Select(e => Comp.FactionById(e.a)).Distinct().ToList());
            relationEdits.Clear();
        }

        // A world at war with every trader can still book one once relations are neutralized;
        // otherwise no carrier exists and the case skips loudly.
        private static Faction PickCarrier(List<Faction> factions)
        {
            List<Faction> traders = factions.Where(TradesSilverCaravans).ToList();
            Faction carrier = traders.FirstOrDefault(f => Peace(f, Faction.OfPlayer));
            if (carrier == null && traders.Count != 0)
            {
                foreach (Faction f in traders) Neutralize(f, Faction.OfPlayer);
                carrier = traders.FirstOrDefault(f => Peace(f, Faction.OfPlayer));
            }
            if (carrier == null) throw new FixtureSkip(traders.Count == 0 ? "no candidate faction has a silver caravan trader kind" : "no silver-trading faction is at peace");
            return carrier;
        }

        private static Faction PickRequester(List<Faction> factions, Faction carrier)
        {
            Faction Requester() => factions.FirstOrDefault(f => f != carrier && HasMember(f) && Peace(f, Faction.OfPlayer) && Peace(f, carrier))
                ?? factions.FirstOrDefault(f => f != carrier && HasMember(f) && Peace(f, carrier));
            Faction requester = Requester();
            if (requester == null)
            {
                foreach (Faction f in factions.Where(f => f != carrier && HasMember(f)))
                {
                    Neutralize(f, Faction.OfPlayer);
                    Neutralize(f, carrier);
                }
                requester = Requester();
            }
            if (requester == null) throw new FixtureSkip("no other faction has a humanlike member at peace with the carrier");
            return requester;
        }

        // c12 forces every candidate hostile to the player and neutral among themselves, so the
        // requester can only come from the fallback pick; the fixture skips and the exit undoes all of it.
        private static bool fallbackStaged;
        private static int fallbackRequester;
        private static readonly List<(int faction, FactionRelationKind fromPlayer, FactionRelationKind toPlayer)> fallbackSnapshot = new();
        private static readonly List<(int a, int b, FactionRelationKind kind)> fallbackPairSnapshot = new();

        private static List<Faction> Candidates() => Find.FactionManager.AllFactionsListForReading
            .Where(f => FactionState.IsSimulated(f) && !f.defeated && !f.def.permanentEnemy
                && Bridge.NearestSettlement(f, Home.Tile) != null).ToList();

        private static void StageFallback()
        {
            fallbackStaged = true;
            fallbackSnapshot.Clear();
            fallbackPairSnapshot.Clear();
            List<Faction> candidates = Candidates();
            foreach (Faction f in candidates)
            {
                fallbackSnapshot.Add((f.loadID, f.RelationWith(Faction.OfPlayer).kind, Faction.OfPlayer.RelationWith(f).kind));
                f.RelationWith(Faction.OfPlayer).kind = FactionRelationKind.Hostile;
                Faction.OfPlayer.RelationWith(f).kind = FactionRelationKind.Hostile;
            }
            foreach (Faction a in candidates)
                foreach (Faction b in candidates)
                    if (a != b)
                    {
                        var relation = a.RelationWith(b);
                        fallbackPairSnapshot.Add((a.loadID, b.loadID, relation.kind));
                        relation.kind = FactionRelationKind.Neutral;
                    }
            // PickCarrier neutralizes every trader to the player first; bar the other traders from
            // the carrier so the fallback pick lands on a faction still hostile to the player.
            Faction carrier = candidates.Where(TradesSilverCaravans).FirstOrDefault();
            if (carrier != null)
                foreach (Faction t in candidates.Where(f => f != carrier && TradesSilverCaravans(f)))
                {
                    t.RelationWith(carrier).kind = FactionRelationKind.Hostile;
                    carrier.RelationWith(t).kind = FactionRelationKind.Hostile;
                }
            TellMaps(candidates);
            Trace($"c12 staged: {candidates.Count} candidates forced hostile to the player and neutral among themselves");
        }

        private static void UnstageFallback()
        {
            fallbackStaged = false;
            try
            {
                if (fallbackRequester > 0)
                {
                    Faction r = Comp.FactionById(fallbackRequester);
                    if (r == null || r.RelationWith(Faction.OfPlayer).kind != FactionRelationKind.Hostile ||
                        Faction.OfPlayer.RelationWith(r).kind != FactionRelationKind.Hostile)
                        failures.Add("c12 fallback requester relation leaked past its skip");
                    else
                    {
                        casesRan++; // the only outcome in which c12 has checked anything
                        Trace("c12 fallback requester relations restored by the skip exit");
                    }
                }
                else Trace("c12 staged; no fallback requester materialized");
            }
            finally
            {
                foreach (var (id, fromPlayer, toPlayer) in fallbackSnapshot)
                {
                    Faction f = Comp.FactionById(id);
                    if (f != null)
                    {
                        f.RelationWith(Faction.OfPlayer).kind = fromPlayer;
                        Faction.OfPlayer.RelationWith(f).kind = toPlayer;
                    }
                }
                foreach (var (a, b, kind) in fallbackPairSnapshot)
                {
                    Faction af = Comp.FactionById(a), bf = Comp.FactionById(b);
                    if (af != null && bf != null) af.RelationWith(bf).kind = kind;
                }
                TellMaps(fallbackSnapshot.Select(x => Comp.FactionById(x.Item1)).ToList());
                fallbackSnapshot.Clear();
                fallbackPairSnapshot.Clear();
                fallbackRequester = 0;
            }
        }

        private static void Observe(WarDeadRecord r, Faction requester)
        {
            asks.Add(r.id);
            Corpse body = WarDead.BodyOf(r);
            Map map = body?.MapHeld;
            bool peace = Peace(requester, Faction.OfPlayer);
            if (peace) peaceful.Add(r.id);
            string blocked = LocalProblem(r, body, map);
            if (blocked == null) loose.Add(r.id);
            else action.Add(r.id);

            Settlement town = map == null ? null : Find.WorldObjects.Settlements
                .Where(s => s.Tile.Valid && s.Tile.Layer == map.Tile.Layer && WarDead.AcceptsAt(r, s))
                .OrderBy(s => Find.WorldGrid.ApproxDistanceInTiles(map.Tile, s.Tile)).ThenBy(s => s.ID).FirstOrDefault();
            float kg = body?.GetStatValue(StatDefOf.Mass) ?? 0;
            int silver = map == null ? 0 : Demands.ColonySilver(map);
            int left = r.deadlineTick - Now;
            int edges = 0, travel = 0, approach = 0;
            bool path = town != null && Leg(map.Tile, town.Tile, out edges, out travel);
            double price = 40 + Math.Ceiling(edges * (double)kg * 2 / 35);
            if (town == null) blocked ??= "no-town";
            if (!path) blocked ??= "no-path";
            if (!float.IsFinite(kg) || kg <= 0 || price > int.MaxValue) blocked ??= "invalid-load";
            if (travel > left) blocked ??= "late";
            if (!WarDead.Active || !LivingWorldStartup.SimulationReady || !LivingWorldMod.Settings.worldParties) blocked ??= "off";

            void Record(bool family, string reason, int trader = -1, float free = 0)
            {
                string route = family ? "kin" : "paid";
                if (reason == null && !(family ? kin : paid).Add(r.id)) return;
                if (!seen.Add((r.id, route, trader, reason))) return;
                Report($"ask={r.id} body={r.corpseId} route={route} result={reason ?? "first-quote"} peace={peace} trader={trader} town={town?.ID} " +
                    $"kg={kg:F2} freeKg={free:F2} edges={edges} approach={approach} travel={travel} left={left} fee={(family ? 0 : price)} silver={silver}");
            }

            // The visitors' def is the existing foot equivalent. Entry with two generated adults remains conditional.
            string kinProblem = blocked;
            if (!peace) kinProblem ??= "hostile";
            else if (!HasMember(requester)) kinProblem ??= "kind";
            else if (!PartyBudget.CanMake(LWPartyDefOf.LW_Visitors) || !Bridge.PartiesAllowed(requester)) kinProblem ??= "cap";
            else if (town != null && !Leg(town.Tile, map.Tile, out _, out approach)) kinProblem ??= "approach-path";
            else if ((long)travel + approach > left) kinProblem ??= "late";
            Record(true, kinProblem);

            bool found = false;
            if (map?.IsPlayerHome == true)
                foreach (Lord lord in map.lordManager.lords)
                {
                    if (lord.LordJob is not LordJob_TradeWithColony || TraderCaravanUtility.FindTrader(lord) is not { Spawned: true } trader) continue;
                    found = true;
                    string refusal = Merchant(lord, trader, requester, map, body, out float free);
                    if (refusal == null)
                    {
                        overlap.Add(r.id);
                        if (!peace) hostileOverlap.Add(r.id);
                        if (free < kg) refusal = "capacity";
                        else if (silver < price) refusal = "silver";
                    }
                    Record(false, blocked ?? refusal, trader.thingIDNumber, free);
                }
            if (!found) Record(false, blocked ?? "no-trader");
        }

        private static string LocalProblem(WarDeadRecord r, Corpse body, Map map)
        {
            if (WarDead.Validate(r) is WarDeadEnd why) return why.ToString();
            if (body?.Spawned != true || body.InnerPawn != r.pawn || body.timeOfDeath != r.diedTick) return "held-or-missing";
            if (!map.IsPlayerHome || !map.Tile.Layer.IsRootSurface || map.Parent?.Spawned != true || map.Parent.Map != map || !map.CanEverExit) return "map";
            if (body.Position.Fogged(map)) return "fog";
            if (body.IsForbidden(Faction.OfPlayer)) return "forbidden";
            if (map.reservationManager.IsReserved(body) || map.physicalInteractionReservationManager.IsReserved(body)) return "reserved";
            foreach (IntVec3 c in CellRect.WholeMap(map).EdgeCells)
                if (c.Standable(map) && !c.GetTerrain(map).dangerous && !c.Fogged(map) && (map.TileInfo.AllowRoofedEdgeWalkIn || !c.Roofed(map))
                    && map.reachability.CanReachColony(c) && map.reachability.CanReach(c, body, PathEndMode.Touch, TraverseMode.NoPassClosedDoors, Danger.Some))
                    return null;
            return "no-edge";
        }

        private static bool Mobile(Pawn p, Map map) => p.Spawned && p.Map == map && !p.Dead && !p.Downed && !p.IsPrisoner && !p.InMentalState
            && p.health.capacities.CapableOf(PawnCapacityDefOf.Moving);

        private static string Merchant(Lord lord, Pawn trader, Faction requester, Map map, Corpse body, out float free)
        {
            free = 0;
            Faction f = trader.Faction;
            if (f == null || f == requester || f == Faction.OfPlayer || f.defeated || f.def.permanentEnemy || !FactionState.IsSimulated(f)
                || !Find.FactionManager.AllFactionsListForReading.Contains(f) || !Peace(f, requester) || !Peace(f, Faction.OfPlayer)) return "relations";
            if (!Bridge.PartiesAllowed(f) || !PartyBudget.CanMake(LWPartyDefOf.LW_Merchants)) return "cap";
            if (lord.faction != f || trader.GetLord() != lord || Bridge.ContextOf(lord) is not { kind: ContextKind.Trade } ctx || ctx.factionId != f.loadID ||
                LivingWorldComponent.WorldObjectById(ctx.originId) is not Settlement { Spawned: true } origin || origin.Faction != f) return "source";
            if (!Mobile(trader, map) || !trader.RaceProps.Humanlike || !trader.Awake() || !((ITrader)trader).CanTradeNow || trader.mindState.traderDismissed ||
                trader.TraderKind?.tradeCurrency != TradeCurrency.Silver || f.def.caravanTraderKinds?.Contains(trader.TraderKind) != true) return "trader";
            if (!Dismissible(lord)) return "graph";
            if (!map.mapPawns.FreeColonistsSpawned.Any(p => Mobile(p, map) && p.Awake() && p.skills?.GetSkill(SkillDefOf.Social).TotallyDisabled == false
                && p.CanReach(trader, PathEndMode.OnCell, Danger.Deadly) && p.CanTradeWith(f, trader.TraderKind).Accepted)) return "negotiator";
            free = FreeCapacity(lord,map);
            if (body?.Spawned != true || trader.carryTracker?.CarriedThing != null || trader.carryTracker?.AvailableStackSpace(body.def) is not >= 1 ||
                !trader.CanReach(body, PathEndMode.Touch, Danger.Some) || !map.reachability.CanReachMapEdge(body.Position, TraverseParms.For(trader, Danger.Some))) return "carry";
            return null;
        }

        private static float FreeCapacity(Lord lord, Map map)
        {
            float free = 0;
            foreach (Pawn p in lord.ownedPawns)
            {
                if (!Mobile(p, map) || p.GetTraderCaravanRole() == TraderCaravanRole.Chattel) continue;
                free += MassUtility.Capacity(p) - MassUtility.GearAndInventoryMass(p);
                if (p.carryTracker?.CarriedThing is Thing held) free -= held.stackCount * held.GetStatValue(StatDefOf.Mass);
            }
            return free;
        }

        private static bool Dismissible(Lord lord)
        {
            Transition[] exits = lord.Graph.transitions.Where(t => t.target is LordToil_ExitMapAndEscortCarriers && t.triggers is [Trigger_Custom]).ToArray();
            if (exits.Length != 1) return false;
            Transition exit = exits[0];
            return exit.sources.Count == 2 && exit.sources.Contains(lord.CurLordToil) && exit.sources.Contains(lord.Graph.StartingToil)
                && lord.Graph.StartingToil is LordToil_Travel && exit.sources.Any(s => s.GetType().FullName == "RimWorld.LordToil_DefendTraderCaravan" &&
                    lord.Graph.transitions.Any(t => t.target == s && t.sources.Contains(lord.Graph.StartingToil) && t.triggers is [Trigger_Memo]))
                && exit.preActions is [TransitionAction_Message] && exit.postActions is [TransitionAction_WakeAll, TransitionAction_EndAllJobs];
        }

        private static bool Leg(PlanetTile from, PlanetTile to, out int edges, out int ticks)
        {
            edges = ticks = 0;
            if (from == to || !from.Valid || !to.Valid || from.Layer != to.Layer) return false;
            WorldPath path = from.Layer.Pather.FindPath(from, to, null);
            try
            {
                if (path?.Found != true || path.NodeCount < 2 || path.FirstNode != from || path.LastNode != to) return false;
                var nodes = path.NodesReversed;
                edges = nodes.Count - 1;
                for (int i = edges; i > 0; --i)
                {
                    if (!Find.WorldGrid.IsNeighbor(nodes[i], nodes[i - 1])) return false;
                    ticks = checked(ticks + Caravan_PathFollower.CostToMove(3300, nodes[i], nodes[i - 1]));
                }
                return edges > 0 && ticks > 0;
            }
            finally { path?.ReleaseToPool(); }
        }

        private static string Counts() =>
            $"days={((loss < 0 ? Now : loss) - AutoTest.StartTick) / (double)GenDate.TicksPerDay:F4} wipe={loss} support={support} " +
            $"reloads={reloads} bridgeHook={bridgeHook} injections={injectedHourly}/{injectedAgain}/{injectedRaid} figures={figures.Count} raids={landed.Count} visits={visits.Count} " +
            $"offers={offers.Count} active={active.Count} asks={asks.Count} loose={loose.Count} action={action.Count} peace={peaceful.Count} compatible={overlap.Count} " +
            $"hostileCompatible={hostileOverlap.Count} kinConditional={kin.Count} paid={paid.Count} pickups=0";

        private static IEnumerable<string> Results()
        {
            try
            {
                Sample();
                Report($"final {Counts()}");
                if (!WarDead.Armed || reloads != 1 || AutoTest.Days != 60) yield return "census requires armed 60-day run with one reload";
                if (bridgeHook || injectedHourly + injectedAgain + injectedRaid != 0) yield return "scripted census traffic";
            }
            finally
            {
                observing = WarDead.Armed = false;
                observers.UnpatchAll(observers.Id);
            }
        }
    }
}
