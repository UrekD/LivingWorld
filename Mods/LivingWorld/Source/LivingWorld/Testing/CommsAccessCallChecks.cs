using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using UnityEngine.InputSystem;
using Verse;
using Verse.AI;
using Verse.AI.Group;
using static LivingWorld.Testing.CommsHubChecks;

namespace LivingWorld.Testing;

internal static class CommsAccessCallChecks
{
    internal const string Plan = "comms-access-call";
    internal const string Call = "Call on radio";
    internal const string NoPower = "The comms console on this map has no power.";
    private const int RequiredCases = 36;
    internal static string RequestedPlan => GenCommandLine.TryGetCommandLineArg("livingworld-plan", out string plan)
        && !plan.NullOrEmpty() ? plan : Environment.GetEnvironmentVariable("LIVINGWORLD_PLAN");

    private static readonly List<string> Problems = new();
    private static CallFixture check;
    private static IEnumerator<Func<bool>> cases;
    private static Func<bool> pending;
    private static float deadline;
    private static bool checkingBeforeReload;
    private static bool advanceHarness;
    private static readonly Action Checkpoint = AccessTools.MethodDelegate<Action>(AccessTools.DeclaredMethod(typeof(AutoTest), "SaveAndReload"));
    private static readonly Action Evaluate = AccessTools.MethodDelegate<Action>(AccessTools.DeclaredMethod(typeof(AutoTest), "Evaluate"));
    private static readonly System.Diagnostics.Stopwatch WatchClock =
        AccessTools.StaticFieldRefAccess<System.Diagnostics.Stopwatch>(typeof(AutoTest), "watchClock");
    private static ref long TickWatchdogStamp => ref AccessTools.StaticFieldRefAccess<long>(typeof(AutoTest), "lastTickMs");
    private static readonly List<string> Executed = new();
    private static readonly List<string> Skipped = new();
    private static readonly Harmony Foreign = new("urekd.livingworld.test.comms-access-call");
    private static Action<Building_CommsConsole, FloatMenuOption> factoryCallback;
    private static Job reservation;
    private static Faction excludedTarget;
    private static (Action run, bool atEnd)? finalTargetProbe;
    private static Action oldChoice;
    internal static CallFixture Active { get; private set; }

    [HarmonyPatch]
    private static class Observe
    {
        private static bool Prepare() => RequestedPlan is Plan or "uitour";

        [HarmonyPostfix, HarmonyPatch(typeof(CommsHubChecks), nameof(Register))]
        private static void RegisterCall(bool __runOriginal)
        {
            if (!__runOriginal || AutoTest.Plan != Plan) return;
            if (AccessTools.Inner(typeof(Page_Factions), "RadioPicker") != null)
                AutoTest.OnBegin.Add(() => Start(beforeReload: true));
            AutoTest.AfterReload.Add(() => Start(beforeReload: false));
            AutoTest.Checks.Add(() => Problems);
        }

        [HarmonyPrefix, HarmonyPatch(typeof(AutoTest), "RunTicks")]
        private static bool DuringChecks()
        {
            if (AutoTest.Plan != Plan) return true;
            if (check == null)
            {
                if (!advanceHarness) return true;
                advanceHarness = false;
                if (checkingBeforeReload && Problems.Count == 0) Checkpoint();
                else
                {
                    Log.Message($"[LivingWorld:test] {Plan} required={RequiredCases} passed={Executed.Count} " +
                        $"skipped={Skipped.Count} [{string.Join(", ", Skipped)}]");
                    Evaluate();
                }
                return false;
            }
            try
            {
                if (pending != null && !pending())
                {
                    check.Updates++;
                    Expect(Time.realtimeSinceStartup < deadline, $"timed out waiting for {check.WaitingFor}: {check.PaintState}");
                    return false;
                }
                if (cases.MoveNext())
                {
                    // These witnesses advance through UI frames while the game tick loop is paused.
                    System.Threading.Interlocked.Exchange(ref TickWatchdogStamp, WatchClock.ElapsedMilliseconds);
                    pending = cases.Current;
                    deadline = Time.realtimeSinceStartup + 45f;
                    return false;
                }
            }
            catch (Exception error)
            {
                Problems.Add($"{Plan}: {error.Message}");
                Log.Message($"[LivingWorld:test] {Plan} FAIL {error}");
            }
            Stop();
            advanceHarness = true;
            return false;
        }

        // The two steps before the window stack: the host's drawn frame, and the game's own GUI root.
        [HarmonyPrefix, HarmonyPatch("RimWorldWaylith.Imgui.ImguiDispatch", "Draw", MethodType.Normal)]
        private static void CountFrame() { if (Active is { } rig) rig.HostFrames++; }

        [HarmonyPrefix, HarmonyPatch(typeof(Root), nameof(Root.OnGUI))]
        private static void CountRoot()
        {
            if (Active is not { } rig) return;
            rig.RootPasses++;
            if (LongEventHandler.ShouldWaitForEvent) rig.RootWaits++;
        }

        [HarmonyPrefix, HarmonyPatch(typeof(WindowStack), nameof(WindowStack.WindowStackOnGUI))]
        private static void CountGui()
        {
            if (Active is not { } rig) return;
            rig.GuiPasses++;
            if (Event.current?.type == EventType.Repaint) rig.GuiRepaints++;
        }

        [HarmonyPrefix, HarmonyPatch(typeof(Page_Factions), nameof(Page_Factions.Draw))]
        private static void BeginCards(Page_Factions __instance, Rect rect)
        {
            if (Active is { } rig && __instance == rig.Page && rig.Repainting(rig.Chronicle))
                rig.BeginCards(rect);
        }

        [HarmonyPostfix, HarmonyPatch(typeof(Page_Factions), nameof(Page_Factions.Draw))]
        private static void EndCards(Page_Factions __instance)
        {
            if (Active is { } rig && __instance == rig.Page && rig.Repainting(rig.Chronicle))
                rig.EndCards();
        }

        [HarmonyPostfix, HarmonyPatch(typeof(Widgets), nameof(Widgets.Label), typeof(Rect), typeof(string))]
        private static void Label(Rect rect, string label) => Active?.Label(rect, label);

        [HarmonyPostfix, HarmonyPatch(typeof(Widgets), nameof(Widgets.ButtonText),
            typeof(Rect), typeof(string), typeof(bool), typeof(bool), typeof(bool), typeof(TextAnchor?))]
        private static void Button(Rect rect, string label, bool active) => Active?.Button(rect, label, active);

        [HarmonyPrefix, HarmonyPatch(typeof(Widgets), nameof(Widgets.BeginScrollView))]
        private static void BeginPicker(Rect outRect, Rect viewRect) => Active?.BeginPicker(outRect, viewRect);

        [HarmonyPrefix, HarmonyPatch(typeof(LessonAutoActivator), nameof(LessonAutoActivator.TeachOpportunity),
            typeof(ConceptDef), typeof(Thing), typeof(OpportunityType))]
        private static bool TeachRadioLesson(ConceptDef conc) => Active?.SpawningConsole != true || !IsRadioLesson(conc);

        [HarmonyPrefix, HarmonyPatch(typeof(PlayerKnowledgeDatabase), nameof(PlayerKnowledgeDatabase.KnowledgeDemonstrated))]
        private static bool LearnRadioLesson(ConceptDef conc) => Active?.OrderingFixtureCall != true || conc != ConceptDefOf.OpeningComms;

        [HarmonyPrefix, HarmonyPatch(typeof(Building_CommsConsole), nameof(Building_CommsConsole.GiveUseCommsJob))]
        private static void BeginFixtureCall(Building_CommsConsole __instance, out CallFixture __state)
        {
            __state = Active is { } rig && __instance == rig.Console ? rig : null;
            if (__state != null) __state.OrderingFixtureCall = true;
        }

        [HarmonyFinalizer, HarmonyPatch(typeof(Building_CommsConsole), nameof(Building_CommsConsole.GiveUseCommsJob))]
        private static void EndFixtureCall(CallFixture __state)
        {
            if (__state != null) __state.OrderingFixtureCall = false;
        }

        [HarmonyPrefix, HarmonyPatch("RimWorldWaylith.Imgui.ImguiDispatch", "DispatchInput", MethodType.Normal)]
        private static void InputPass() => Active?.SendClick();

        [HarmonyPrefix, HarmonyPatch(typeof(AutoTest), "RunTicksFor")]
        private static bool KeepTourPaused() => Active == null;

        [HarmonyPostfix, HarmonyPatch(typeof(Dialog_Negotiation), MethodType.Constructor,
            typeof(Pawn), typeof(ICommunicable), typeof(DiaNode), typeof(bool))]
        private static void RadioMode(Dialog_Negotiation __instance, bool __3)
        {
            if (__3 && Active is { } rig) rig.RadioGreeting = __instance;
        }

        [HarmonyPrefix, HarmonyPatch(typeof(Pawn_JobTracker), nameof(Pawn_JobTracker.TryTakeOrderedJob))]
        private static void Order(Pawn_JobTracker __instance, Job job)
        {
            if (Active is { } rig && job?.def == JobDefOf.UseCommsConsole)
                rig.Orders.Add((Field<Pawn>(__instance, "pawn"), job));
        }
    }

    private static void Start(bool beforeReload)
    {
        checkingBeforeReload = beforeReload;
        check = new CallFixture();
        try
        {
            check.SetUp();
            cases = (beforeReload ? BeforeReload(check) : CheckPrimary(check)).GetEnumerator();
        }
        catch (Exception error)
        {
            Log.Message($"[LivingWorld:test] {Plan} fixture: {error.Message}");
            Problems.Add(error.Message);
            Log.Message($"[LivingWorld:test] {Plan} required fixture missing or invalid");
            Stop();
            advanceHarness = true;
        }
    }

    private static void Stop()
    {
        cases?.Dispose();
        cases = null;
        pending = null;
        try
        {
            check?.Dispose();
            if (checkingBeforeReload && Problems.Count == 0) Record("fixture absent before checkpoint");
        }
        catch (Exception error)
        {
            Problems.Add($"{Plan} teardown: {error.Message}");
            Log.Message($"[LivingWorld:test] {Plan} teardown FAIL {error}");
        }
        check = null;
    }

    private static IEnumerable<Func<bool>> CheckPrimary(CallFixture rig)
    {
        rig.WaitingFor = "the exact faction card";
        yield return () => rig.CardPainted;
        rig.AssertEnabledAction();
        rig.Click(rig.CardAt);
        rig.WaitingFor = "the operator picker";
        yield return () => rig.CallerAt.HasValue && !rig.ClickPending;
        rig.AssertPicker();
        var selected = ReplayChoice(rig);
        rig.Click(rig.CallerAt.Value);
        yield return () => !rig.ClickPending;
        rig.AssertOrderAndGreeting();
        selected();
        Expect(rig.Orders.Count == 1, "a successful choice replay issued another order");
        rig.Orders.Clear();
        Record("native order, greeting, duplicate names, replay and legacy Diplomacy");

        Expect(oldChoice != null, "no real picker captured before save/reload");
        oldChoice();
        oldChoice = null;
        Expect(rig.Orders.Count == 0, "pre-reload picker issued an order in the new game");
        Record("save/reload");
        CheckChoices(rig);
        var originalName = rig.Caller.Name;
        var longName = new NameSingle("An unusually long shared colonist name with a distinct radio operator ID");
        try
        {
            rig.Caller.Name = rig.Other.Name = longName;
            rig.OpenLifecyclePicker();
            var narrow = rig.Picker.windowRect;
            narrow.width = 230f;
            narrow.height = Mathf.Min(380f, UI.screenHeight);
            rig.Picker.windowRect = narrow;
            rig.WaitingFor = "narrow picker repaint";
            yield return () => rig.PickerPainted;
            rig.AssertPicker();
            Record("long duplicate labels on a narrow picker");
        }
        finally
        {
            rig.Picker.Close(false);
            rig.Caller.Name = rig.Other.Name = originalName;
        }
        string previewProblem = Run("preview fixtures", () => CheckPreview(rig), Plan);
        if (previewProblem != null) Problems.Add(previewProblem);
    }

    private static IEnumerable<Func<bool>> BeforeReload(CallFixture rig)
    {
        rig.WaitingFor = "the exact faction card";
        yield return () => rig.CardPainted;
        rig.AssertEnabledAction();
        rig.Click(rig.CardAt);
        rig.WaitingFor = "the operator picker";
        yield return () => rig.CallerAt.HasValue && !rig.ClickPending;
        rig.AssertPicker();
        oldChoice = ReplayChoice(rig);
        Expect(rig.Orders.Count == 0, "opening a pre-reload picker issued an order");
    }

    private static void Record(string name)
    {
        Executed.Add(name);
        Log.Message($"[LivingWorld:test] {Plan} {name}: PASS");
    }

    private static void Skip(string name, string reason)
    {
        Skipped.Add(name);
        Log.Message($"[LivingWorld:test] {Plan} {name}: SKIP {reason}");
    }

    private static bool IsRadioLesson(ConceptDef concept) =>
        concept == ConceptDefOf.OpeningComms || concept == ConceptDefOf.BuildOrbitalTradeBeacon;

    private static void DiscardFixturePawn(Pawn pawn)
    {
        if (pawn == null) return;
        if (!pawn.Destroyed && (pawn.Spawned || pawn.holdingOwner != null)) pawn.Destroy();
        var worldPawns = Find.WorldPawns;
        if (worldPawns.Contains(pawn)) worldPawns.RemoveAndDiscardPawnViaGC(pawn);
        else if (!pawn.Discarded) worldPawns.PassToWorld(pawn, PawnDiscardDecideMode.Discard);
        Expect(pawn.Discarded && !worldPawns.Contains(pawn) && !worldPawns.AllPawnsDead.Contains(pawn)
            && Find.Maps.All(map => !map.mapPawns.AllPawns.Contains(pawn)), $"fixture pawn {pawn.ThingID} survived teardown");
    }

    private static Action ReplayChoice(CallFixture rig)
    {
        var picker = rig.Picker;
        var choose = AccessTools.DeclaredMethod(picker.GetType(), "Choose");
        var pawn = rig.Caller;
        return () => choose.Invoke(picker, new object[] { pawn });
    }

    private static (string reason, int stock, int powered, Building_CommsConsole console, Pawn[] pawns) Sample()
    {
        object sample = AccessTools.DeclaredMethod(typeof(Page_Factions), "SampleRadio").Invoke(null, null);
        var properties = Traverse.Create(sample);
        return (properties.Property("Reason").GetValue<string>(), properties.Property("Stock").GetValue<int>(),
            properties.Property("Powered").GetValue<int>(), properties.Property("Console").GetValue<Building_CommsConsole>(),
            properties.Property("Pawns").GetValue<Pawn[]>());
    }

    private static void CheckPreview(CallFixture rig)
    {
        Expect(Sample().console == rig.Console && Sample().pawns.Contains(rig.Caller), "valid preview did not choose the fixture");
        rig.Other.drafter.Drafted = true;
        try
        {
            var operators = Sample().pawns;
            Expect(!rig.Caller.Drafted && operators.Contains(rig.Caller) && operators.Contains(rig.Other),
                "stock single-pawn provider should permit drafted and undrafted callers");
        }
        finally { rig.Other.drafter.Drafted = false; }
        Record("drafted and undrafted callers");
        void Reason(string key)
        {
            string actual = Sample().reason;
            Expect(actual == "LW_Radio_" + key, $"preview expected {key}, saw {actual ?? "a viable pair"}");
        }
        var owner = rig.Map.Parent.Faction;
        rig.Map.Parent.SetFaction(rig.Faction);
        try { Reason("NoHome"); }
        finally { rig.Map.Parent.SetFaction(owner); }
        Record("non-home current map");

        var cells = rig.Console.OccupiedRect();
        var visible = cells.Where(c => !c.Fogged(rig.Map)).ToArray();
        rig.Map.fogGrid.Refog(cells);
        try
        {
            Reason("NoConsole");
            Expect(Sample().stock == 0 && Sample().powered == 0, "fogged console entered counts");
        }
        finally { foreach (var cell in visible) rig.Map.fogGrid.Unfog(cell); }
        Record("absent or wholly fogged stock console");

        rig.Power.PowerOn = false;
        try { Reason("NoPower"); }
        finally { rig.Power.PowerOn = true; }
        var solar = GameConditionMaker.MakeCondition(DefDatabase<GameConditionDef>.GetNamed("SolarFlare"), 60);
        rig.Map.gameConditionManager.RegisterCondition(solar);
        try
        {
            Expect(rig.Power.PowerOn && !rig.Console.CanUseCommsNow, "fixture flare failed to disable the powered console");
            Reason("NoPower");
        }
        finally { solar.End(); }
        Record("unpowered and electricity disabled");

        var restrictions = rig.Map.mapPawns.FreeColonistsSpawned.Where(p => p.playerSettings != null)
            .Select(p => Field<Dictionary<Map, Area>>(p.playerSettings, "allowedAreas"))
            .Select(areas => (areas, hadMap: areas.TryGetValue(rig.Map, out var previous), previous)).ToArray();
        Expect(rig.Map.areaManager.TryMakeNewAllowed(out Area_Allowed area), "fixture needs a temporary allowed area");
        try
        {
            area[rig.Map.Center == rig.Console.Position ? rig.Caller.Position : rig.Map.Center] = true;
            foreach (var (areas, _, _) in restrictions) areas[rig.Map] = area;
            Expect(rig.Console.IsForbidden(rig.Caller) && rig.Console.IsForbidden(rig.Other), "allowed area did not forbid the console");
            Reason("NoPair");
        }
        finally
        {
            foreach (var (areas, hadMap, previous) in restrictions)
            {
                if (hadMap) areas[rig.Map] = previous;
                else areas.Remove(rig.Map);
            }
            area.Delete();
        }
        Record("forbidden console");

        rig.MoveCallerOffCell();
        if (!ClearInteractionCell(rig)) Skip("unreachable console", "interaction cell contains a thing");
        else
        {
            var wall = BlockInteractionCell(rig);
            try
            {
                Expect(!rig.Console.InteractionCell.Standable(rig.Map) ||
                    !rig.Caller.CanReach(rig.Console, PathEndMode.InteractionCell, Danger.Some), "fixture failed to block interaction route");
                Reason("NoPair");
            }
            finally { wall.Destroy(); }
            Record("unreachable console");
        }

        var anesthetic = rig.Caller.health.AddHediff(HediffDefOf.Anesthetic);
        try
        {
            Expect(rig.Caller.Downed && !Sample().pawns.Contains(rig.Caller) && Sample().pawns.Contains(rig.Other),
                "incapacitated caller entered the preview");
        }
        finally { rig.Caller.health.RemoveHediff(anesthetic); }
        Record("incapacitated caller");

        var alternateSite = GenRadial.RadialCellsAround(rig.Console.Position, 15f, useCenter: false).FirstOrDefault(cell =>
        {
            var interaction = ThingUtility.InteractionCellWhenAt(ThingDefOf.CommsConsole, cell, Rot4.North, rig.Map);
            return GenAdj.OccupiedRect(cell, Rot4.North, ThingDefOf.CommsConsole.size).Append(interaction).All(c =>
                c.InBounds(rig.Map) && c != rig.Console.InteractionCell && c.Standable(rig.Map)
                && !c.Fogged(rig.Map) && c.GetThingList(rig.Map).Count == 0)
                && rig.Map.reachability.CanReach(rig.Caller.Position, interaction, PathEndMode.OnCell, TraverseParms.For(rig.Caller, Danger.Some));
        }, IntVec3.Invalid);
        if (!alternateSite.IsValid || !ClearInteractionCell(rig))
            Skip("powerless alternate and viable second console", "no clear alternate site or interaction cell");
        else
        {
            var alternate = rig.DuringConsoleSpawn(() =>
                (Building_CommsConsole)GenSpawn.Spawn(ThingDefOf.CommsConsole, alternateSite, rig.Map, Rot4.North));
            Thing blocked = null;
            try
            {
                alternate.SetFaction(Faction.OfPlayer);
                blocked = BlockInteractionCell(rig);
                rig.Power.PowerOn = false;
                Reason("NoPower");
                Expect(Sample().stock == 2, "powerless alternate did not count as stock");
                rig.Power.PowerOn = true;
                alternate.GetComp<CompPowerTrader>().PowerOn = true;
                Expect(Sample().console == alternate && alternate.thingIDNumber > rig.Console.thingIDNumber,
                    "sampling did not advance from the blocked first console to the viable alternate");
                Record("powerless alternate and viable second console");
            }
            finally
            {
                rig.Power.PowerOn = true;
                blocked?.Destroy();
                alternate.Destroy();
                rig.Map.powerNetManager.UpdatePowerNetsAndConnections_First();
            }
        }

        CheckMultiHome(rig);

        var lordJob = new LordJob_DefendPoint(rig.Caller.Position, addFleeToil: false);
        var lord = LordMaker.MakeNewLord(Faction.OfPlayer, lordJob, rig.Map, new[] { rig.Caller });
        var jobField = Traverse.Create(lord).Field("curJob");
        try
        {
            jobField.SetValue(new LordJob_Ritual());
            Expect(rig.Caller.GetLord() == lord && !FloatMenuMakerMap.ShouldGenerateFloatMenuForPawn(rig.Caller).Accepted,
                "ritual participant did not get the native Lord veto");
            Expect(!Sample().pawns.Contains(rig.Caller) && Sample().pawns.Contains(rig.Other),
                "preview ignored native ritual veto");
        }
        finally
        {
            jobField.SetValue(lordJob);
            rig.Map.lordManager.RemoveLord(lord);
        }
        Record("ritual Lord veto");

        if (!ModsConfig.AnomalyActive) Skip("mutant whitelist", "Anomaly inactive");
        else
        {
            var def = new MutantDef { whitelistedFloatMenuProviders = new() };
            var original = rig.Caller.mutant;
            try
            {
                rig.Caller.mutant = new Pawn_MutantTracker(rig.Caller, def, RotStage.Fresh);
                Expect(rig.Caller.IsMutant && rig.Caller.IsFreeColonist && rig.Caller.CanTakeOrder, "mutant fixture was not a controllable colonist");
                Expect(!Sample().pawns.Contains(rig.Caller), "excluded mutant was eligible");
                def.whitelistedFloatMenuProviders.Add(typeof(FloatMenuOptionProvider_FromThing));
                Expect(Sample().pawns.Contains(rig.Caller), "allowlisted mutant was excluded");
                Record("mutant whitelist");
            }
            finally { rig.Caller.mutant = original; }
        }

        var fullMenu = AccessTools.DeclaredMethod(typeof(Building_CommsConsole), nameof(Building_CommsConsole.GetFloatMenuOptions));
        Foreign.Patch(fullMenu, postfix: new HarmonyMethod(typeof(CommsAccessCallChecks), nameof(AddSentinel)));
        try
        {
            var options = FloatMenuMakerMap.GetOptions(new List<Pawn> { rig.Caller }, rig.Console.DrawPos, out _);
            Expect(options.Any(o => o.Label == Sentinel), "stock right-click dropped the full-menu postfix entry");
        }
        finally { Foreign.Unpatch(fullMenu, HarmonyPatchType.Postfix, Foreign.Id); }
        Expect(rig.Orders.Count == 0, "preview or right-click placed an order");
        Record("stock full-menu postfix");
    }

    private static void CheckMultiHome(CallFixture rig)
    {
        var otherHome = Find.Maps.FirstOrDefault(m => m != rig.Map && m.IsPlayerHome && m.Parent?.Faction == Faction.OfPlayer
            && Territory.LayerOf(m.Tile)?.IsRootSurface == true);
        Settlement parent = null;
        var source = rig.Caller.Position;
        // Preserve the exact input owner so only the calling home can invalidate this choice.
        var mapIndex = Traverse.Create(Current.Game).Field("currentMapIndex");
        sbyte sourceIndex = mapIndex.GetValue<sbyte>();
        try
        {
            if (otherHome == null)
            {
                var tile = PlanetTile.Invalid;
                rig.Map.Tile.Layer.Filler.FloodFill(rig.Map.Tile, t => !Find.World.Impassable(t) && !t.Tile.WaterCovered, (t, steps) =>
                {
                    if (steps > 8) return true;
                    if (steps == 0 || Find.WorldObjects.AnyWorldObjectAt(t)) return false;
                    tile = t;
                    return true;
                });
                if (!tile.Valid)
                {
                    Skip("multi-home and moved caller", "no suitable second home tile");
                    Skip("picker replay from another valid home", "no suitable second home tile");
                    return;
                }
                parent = (Settlement)WorldObjectMaker.MakeWorldObject(tile.LayerDef.SettlementWorldObjectDef);
                parent.Tile = tile;
                parent.Name = "Radio test home";
                parent.SetFaction(Faction.OfPlayer);
                Find.WorldObjects.Add(parent);
                otherHome = GetOrGenerateMapUtility.GetOrGenerateMap(tile, new IntVec3(75, 1, 75), null);
                LongEventDrain.Drain("commsaccess"); // v0.4 s13 round2: the burst has no frames; pump what the map queued
            }
            Expect(otherHome is { IsPlayerHome: true } && Find.Maps.Contains(otherHome) && Find.Maps.Contains(rig.Map),
                "second loaded home fixture invalid");
            rig.OpenLifecyclePicker();
            var replay = ReplayChoice(rig);
            mapIndex.SetValue((sbyte)Find.Maps.ToList().IndexOf(otherHome));
            var otherSample = Sample();
            Expect(otherSample.reason != "LW_Radio_NoHome" && otherSample.console != rig.Console,
                "second home preview reused the original home or was ineligible");
            Expect(rig.Picker.IsOpen && Find.WindowStack.GetsInput(rig.Picker) && Find.WindowStack.GetsInput(rig.Chronicle),
                "switching homes lost the picker input witness");
            replay();
            Expect(rig.Orders.Count == 0 && !rig.Picker.IsOpen, "original home picker dispatched or stayed open after switching");
            Record("picker replay from another valid home");

            mapIndex.SetValue(sourceIndex);
            rig.Caller.DeSpawn();
            var destination = GenRadial.RadialCellsAround(otherHome.Center, 8f, useCenter: true)
                .First(cell => cell.InBounds(otherHome) && cell.Standable(otherHome) && cell.GetFirstPawn(otherHome) == null);
            GenSpawn.Spawn(rig.Caller, destination, otherHome);
            Expect(!Sample().pawns.Contains(rig.Caller) && Sample().pawns.Contains(rig.Other), "source preview used pawn on other home");
            Record("multi-home and moved caller");
        }
        finally
        {
            if (rig.Picker?.IsOpen == true) rig.Picker.Close(false);
            mapIndex.SetValue(sourceIndex);
            if (rig.Caller.Map != rig.Map)
            {
                if (rig.Caller.Spawned) rig.Caller.DeSpawn();
                GenSpawn.Spawn(rig.Caller, source, rig.Map);
            }
            try
            {
                if (parent?.Map is { } temporaryMap)
                {
                    foreach (var pawn in temporaryMap.mapPawns.AllPawns.ToArray()) DiscardFixturePawn(pawn);
                    Expect(temporaryMap.mapPawns.AllPawns.Count == 0, "temporary home still had pawns before deinitialization");
                    Current.Game.DeinitAndRemoveMap(temporaryMap, notifyPlayer: false);
                    Expect(!Find.Maps.Contains(temporaryMap), "temporary home map survived teardown");
                }
            }
            finally
            {
                if (parent?.Spawned == true) parent.Destroy();
            }
        }
    }

    private static bool ClearInteractionCell(CallFixture rig) => rig.Console.InteractionCell.GetThingList(rig.Map).Count == 0;

    private static Thing BlockInteractionCell(CallFixture rig) => GenSpawn.Spawn(
        ThingMaker.MakeThing(ThingDefOf.Wall, ThingDefOf.Steel), rig.Console.InteractionCell, rig.Map);

    private const string Sentinel = "Comms access full-menu sentinel";
    private static void AddSentinel(ref IEnumerable<FloatMenuOption> __result) =>
        __result = __result.Append(new FloatMenuOption(Sentinel, () => { }));

    private static void ForeignOption(Building_CommsConsole console, FloatMenuOption __result) =>
        factoryCallback?.Invoke(console, __result);

    private static void FilterRadioTargets(ref IEnumerable<ICommunicable> __result)
    {
        if (excludedTarget is { } target) __result = __result.Where(t => !ReferenceEquals(t, target));
        if (finalTargetProbe is { } probe) __result = ProbeTargets(__result, probe.run, probe.atEnd);
    }

    private static IEnumerable<ICommunicable> ProbeTargets(IEnumerable<ICommunicable> targets, Action callback, bool atEnd)
    {
        if (!atEnd) callback();
        foreach (var target in targets) yield return target;
        if (atEnd) callback();
    }

    private sealed class Cover : Window
    {
        internal Cover() { layer = WindowLayer.Super; absorbInputAroundWindow = true; }
        public override void DoWindowContents(Rect inRect) { }
    }

    private static void CheckChoices(CallFixture rig)
    {
        var factory = AccessTools.DeclaredMethod(typeof(Faction), nameof(Faction.CommFloatMenuOption));
        var targets = AccessTools.DeclaredMethod(typeof(Building_CommsConsole), nameof(Building_CommsConsole.GetCommTargets));
        Foreign.Patch(factory, postfix: new HarmonyMethod(typeof(CommsAccessCallChecks), nameof(ForeignOption)));
        Foreign.Patch(targets, postfix: new HarmonyMethod(typeof(CommsAccessCallChecks), nameof(FilterRadioTargets)));
        try
        {
            var leader = rig.Faction.leader;
            var leaderName = leader.Name;
            var cover = new Cover();
            var factions = Find.FactionManager.AllFactionsListForReading;
            int factionIndex = factions.IndexOf(rig.Faction);
            // RimWorld rebuilds its main tabs on a normal map switch. Keep this witness focused on
            // the live map check by changing the map index while the original window owns input.
            var mapIndex = Traverse.Create(Current.Game).Field("currentMapIndex");
            sbyte sourceIndex = mapIndex.GetValue<sbyte>();

            var scenes = new (string name, Action change, Action restore)[]
            {
                ("closed picker", () => rig.Picker.Close(false), () => { }),
                ("covered picker", () => Find.WindowStack.Add(cover), () => cover.Close(false)),
                ("left Factions", () => rig.Chronicle.SelectPage(0), () => rig.Chronicle.SelectPage(2)),
                ("reopened Factions", () => { rig.Chronicle.SelectPage(0); rig.Chronicle.SelectPage(2); }, () => { }),
                ("missing map", () => mapIndex.SetValue((sbyte)-1), () => mapIndex.SetValue(sourceIndex)),
                ("lost power", () => rig.Power.PowerOn = false, () => rig.Power.PowerOn = true),
                ("lost reservation", () =>
                {
                    reservation = JobMaker.MakeJob(JobDefOf.Wait);
                    Expect(rig.Other.Reserve(rig.Console, reservation) && !rig.Caller.CanReserve(rig.Console), "fixture reservation did not block caller");
                }, () => rig.Map.reservationManager.Release(rig.Console, rig.Other, reservation)),
                ("missing leader", () => rig.Faction.leader = null, () => rig.Faction.leader = leader),
                ("living leader with missing name", () => leader.Name = null, () => leader.Name = leaderName),
                ("lost exact faction", () => factions.RemoveAt(factionIndex), () => factions.Insert(factionIndex, rig.Faction)),
                ("lost exact native target", () => excludedTarget = rig.Faction, () => excludedTarget = null),
                ("removal revision", () =>
                {
                    using var removal = (IDisposable)Activator.CreateInstance(AccessTools.Inner(typeof(LivingWorldMod), "RemovalScope"), nonPublic: true);
                }, () => { }),
                ("native option veto", () => { }, () => factoryCallback = null),
                ("foreign thing target", () => factoryCallback = (_, option) => option.revalidateClickTarget = rig.Other, () => factoryCallback = null),
                ("foreign world target", () => factoryCallback = (_, option) => option.revalidateWorldClickTarget = rig.Map.Parent, () => factoryCallback = null),
                ("foreign callback and replay", () => { }, () => rig.Power.PowerOn = true),
                ("covered after native factory", () => factoryCallback = (_, _) => Find.WindowStack.Add(cover), () => { if (cover.IsOpen) cover.Close(false); }),
                ("final target enumeration cuts power", () => { }, () => rig.Power.PowerOn = true),
                ("final target enumeration changes map", () => { }, () => mapIndex.SetValue(sourceIndex))
            };

            foreach (var scene in scenes)
            {
                rig.OpenLifecyclePicker();
                var choose = ReplayChoice(rig);
                int callbackCount = 0;
                int finalProbes = 0;
                try
                {
                    scene.change();
                    if (scene.name == "native option veto")
                        factoryCallback = (_, option) =>
                        {
                            Expect(option is { Disabled: false, action: not null }, "fixture did not produce an enabled native option");
                            callbackCount++;
                            option.Disabled = true;
                        };
                    if (scene.name == "foreign callback and replay")
                        factoryCallback = (console, option) =>
                        {
                            callbackCount++;
                            Expect(console == rig.Console && option is { Disabled: false, action: not null }, "foreign callback lacked enabled native option");
                            if (callbackCount == 1) choose();
                            rig.Power.PowerOn = false;
                        };
                    if (scene.name is "final target enumeration cuts power" or "final target enumeration changes map")
                        factoryCallback = (_, option) =>
                        {
                            Expect(option is { Disabled: false, action: not null }, "final target probe lacked an enabled option");
                            bool changeMap = scene.name == "final target enumeration changes map";
                            finalTargetProbe = (() =>
                            {
                                finalProbes++;
                                if (changeMap) mapIndex.SetValue((sbyte)-1);
                                else rig.Power.PowerOn = false;
                                Log.Message($"[LivingWorld:test] {Plan} ran {scene.name} callback");
                            }, changeMap);
                        };
                    choose();
                    Expect(rig.Orders.Count == 0, $"{scene.name} issued a radio order");
                    if (factoryCallback != null && scene.name.StartsWith("final target enumeration", StringComparison.Ordinal))
                        Expect(finalProbes == 1, $"{scene.name} did not exhaust the final target iterator");
                    if (scene.name == "covered after native factory")
                    {
                        Expect(cover.IsOpen, "factory did not cover the picker");
                        cover.Close(false);
                        if (rig.Picker.IsOpen) rig.Picker.WindowUpdate();
                        Expect(!rig.Picker.IsOpen, "consumed picker stayed open after regaining input");
                    }
                    if (scene.name is "native option veto" or "foreign callback and replay")
                        Expect(callbackCount == 1, $"{scene.name} did not exercise the native factory exactly once");
                    Record(scene.name);
                }
                catch (Exception error)
                {
                    string failure = $"{Plan} {scene.name}: FAIL {error.GetBaseException().Message}";
                    Problems.Add(failure);
                    Log.Message($"[LivingWorld:test] {failure}");
                }
                finally
                {
                    finalTargetProbe = null;
                    factoryCallback = null;
                    scene.restore();
                    rig.Picker?.Close(doCloseSound: false);
                    rig.Page.OnOpen();
                }
                if (rig.Orders.Count != 0)
                {
                    // Keep testing after a stale order in the fail-first build.
                    Find.WindowStack.WindowOfType<Dialog_Negotiation>()?.Close(false);
                    if (rig.Caller.CurJob?.def == JobDefOf.UseCommsConsole)
                        rig.Caller.jobs.EndCurrentJob(JobCondition.InterruptForced, startNewJob: false);
                    rig.MoveCallerOffCell();
                    rig.Orders.Clear();
                }
            }
        }
        finally
        {
            factoryCallback = null;
            excludedTarget = null;
            Foreign.Unpatch(targets, HarmonyPatchType.Postfix, Foreign.Id);
            Foreign.Unpatch(factory, HarmonyPatchType.Postfix, Foreign.Id);
        }
    }

    internal sealed class CallFixture : IDisposable
    {
        private readonly RadioFixture radio = new();
        private readonly Vector3 oldMouse = Input.mousePosition;
        private readonly MainButtonDef oldTab = Find.MainTabsRoot.OpenTab;
        private readonly Map oldMap = Find.CurrentMap;
        private readonly TimeSpeed speed = Find.TickManager.CurTimeSpeed;
        private (Vector2 point, bool pressed)? click;
        private Rect cardView;
        private Rect pickerView;
        private bool exactCard;
        private bool cardNameVisible;
        private bool sawAction;
        private bool sawDiplomacy;
        private bool enabled;
        private Vector2? nameAt;
        private Window picker;
        private string pickerTitle;
        private string pickerRows;
        private IntVec3 callerCell;
        private Rect oldChronicleRect;
        private HashSet<IntVec3> homeArea;
        private (ConceptDef, bool, bool, float)[] lessonsBefore;
        internal bool SpawningConsole { get; private set; }
        internal bool OrderingFixtureCall { get; set; }
        internal Pawn Other { get; private set; }
        internal Page_Factions Page { get; private set; }
        internal MainTabWindow_Chronicle Chronicle { get; private set; }
        internal Pawn Caller => radio.Caller;
        internal Faction Faction => radio.Faction;
        internal Map Map => radio.Map;
        internal Building_CommsConsole Console => radio.Console;
        internal CompPowerTrader Power => Console.GetComp<CompPowerTrader>();
        internal readonly List<(Pawn pawn, Job job)> Orders = new();
        internal bool CardPainted { get; private set; }
        // What the screen did while a wait ran: without repaints there is no card to see.
        internal int Updates, HostFrames, RootPasses, RootWaits, GuiPasses, GuiRepaints, PageRepaints;
        private readonly HashSet<string> cardNames = new();
        internal string WaitingFor { get; set; }
        internal string PaintState => $"Chronicle open={Chronicle?.IsOpen} input={Find.WindowStack.GetsInput(Chronicle)} " +
            $"card={CardPainted} enabled={EnabledPainted} picker open={picker?.IsOpen} title visible={PickerPainted} " +
            $"caller visible={CallerAt.HasValue} alternate visible={OtherAt.HasValue} click pending={ClickPending} " +
            $"viewport={pickerView} rows={pickerRows} updates={Updates} host frames={HostFrames} root passes={RootPasses} waiting={RootWaits} gui passes={GuiPasses} repaints={GuiRepaints} " +
            $"page repaints={PageRepaints} card names=[{string.Join(", ", cardNames)}] card view={cardView} name at={nameAt} " +
            $"focus={Page_Factions.pendingFocus}/{Page?.focusedFaction} screen={Screen.width}x{Screen.height} scale={Prefs.UIScale} " +
            $"mouse={Input.mousePosition} game focused={Application.isFocused}";
        internal bool EnabledPainted => CardPainted && sawAction && enabled;
        internal void OpenLifecyclePicker()
        {
            // The primary check drives both controls. The replay cases reopen the same shipped window
            // with a fresh sample so each mutation starts with a live, uncovered input owner.
            var stack = Find.WindowStack;
            if (!stack.IsOpen(Chronicle)) Find.MainTabsRoot.SetCurrentTab(Chronicle.def, playSound: false);
            Expect(stack.IsOpen(Chronicle) && stack.GetsInput(Chronicle) && Orders.Count == 0,
                "lifecycle fixture lost the Chronicle input owner");
            object sample = AccessTools.DeclaredMethod(typeof(Page_Factions), "SampleRadio").Invoke(null, null);
            var data = Traverse.Create(sample);
            Expect(data.Property("Console").GetValue<Building_CommsConsole>() == Console
                && data.Property("Pawns").GetValue<Pawn[]>().Contains(Caller), "lifecycle fixture has no exact pair");
            Type pickerType = AccessTools.Inner(typeof(Page_Factions), "RadioPicker");
            picker = (Window)Activator.CreateInstance(pickerType, System.Reflection.BindingFlags.Instance
                | System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.NonPublic, binder: null,
                args: new[] { (object)Page, stack, Chronicle, Faction, sample }, culture: null);
            stack.Add(picker);
            Expect(stack.IsOpen(picker) && stack.GetsInput(picker) && stack.GetsInput(Chronicle) && Orders.Count == 0,
                "lifecycle picker did not open for the exact Chronicle");
        }
        internal bool DisabledPowerPainted { get; private set; }
        internal bool PickerPainted => picker?.IsOpen == true && pickerTitle == Title;
        internal bool PickerReady => PickerPainted && CallerAt.HasValue && OtherAt.HasValue;
        internal Vector2 CardAt { get; private set; }
        internal Vector2? CallerAt { get; private set; }
        internal Vector2? OtherAt { get; private set; }
        internal bool ClickPending => click.HasValue;
        internal Window Picker => picker;
        internal Dialog_Negotiation RadioGreeting { get; set; }
        private string Title => $"Choose a colonist to call {Faction.Name} from {Map.Parent.LabelCap}";
        private string PawnLabel(Pawn pawn) => $"{pawn.LabelShortCap} ({pawn.thingIDNumber})";

        internal void SetUp()
        {
            Active = this;
            Find.TickManager.CurTimeSpeed = TimeSpeed.Paused;
            CameraJumper.TryHideWorld();
            if (Map == null || oldMap != Map || !Map.IsPlayerHome || Map.Parent?.Faction != RimWorld.Faction.OfPlayer
                || Territory.LayerOf(Map.Tile)?.IsRootSurface != true)
                throw new InvalidOperationException("SKIP no live current Surface home");
            Count("natural");
            homeArea = Map.areaManager.Home.ActiveCells.ToHashSet();
            lessonsBefore = RadioLessons();
            DuringConsoleSpawn(() => { radio.SetUp(); return Console; });
            EnsureClearInteractionCell();
            Console.SetFaction(RimWorld.Faction.OfPlayer);
            Expect(Console.GetType() == typeof(Building_CommsConsole) && Console.def == ThingDefOf.CommsConsole
                && Console.Faction == RimWorld.Faction.OfPlayer && Power.PowerOn && Console.CanUseCommsNow,
                "fixture lacks an owned, powered exact stock console");
            radio.SetRelation(FactionRelationKind.Ally);
            var baseline = radio.Dial();
            Expect(radio.Shortcut(baseline) != null, "fixture stock greeting lacked Regional desk");
            GreetingOptions = Options(baseline);
            baseline.Close(doCloseSound: false);

            var cell = GenAdj.CardinalDirections.Select(offset => Console.InteractionCell + offset).FirstOrDefault(c =>
                c.InBounds(Map) && c.Standable(Map) && c.GetFirstPawn(Map) == null && c.GetDoor(Map) == null && !c.Fogged(Map)
                && Map.reachability.CanReach(c, Console, PathEndMode.InteractionCell, TraverseParms.For(Caller, Danger.Some)), IntVec3.Invalid);
            Expect(cell.IsValid, "SKIP no traversable off-cell fixture site");
            callerCell = cell;
            MoveCallerOffCell();
            Other = PawnGenerator.GeneratePawn(new PawnGenerationRequest(PawnKindDefOf.Colonist, RimWorld.Faction.OfPlayer,
                forceGenerateNewPawn: true, canGeneratePawnRelations: false, forceNoGear: true, forbidAnyTitle: true,
                validatorPostGear: p => p.health.capacities.CapableOf(PawnCapacityDefOf.Talking)));
            Other.Name = Caller.Name;
            var secondCell = GenRadial.RadialCellsAround(Console.InteractionCell, 8f, useCenter: false).FirstOrDefault(c =>
                c.InBounds(Map) && c.DistanceToSquared(Console.InteractionCell) >= 9 && c.Standable(Map)
                && c.GetFirstPawn(Map) == null && !c.Fogged(Map)
                && Map.reachability.CanReach(c, Console, PathEndMode.InteractionCell, TraverseParms.For(Caller, Danger.Some)), IntVec3.Invalid);
            Expect(secondCell.IsValid, "SKIP no distinct second caller cell");
            GenSpawn.Spawn(Other, secondCell, Map);
            Expect(Caller.Position != Console.InteractionCell && Caller.CanReach(Console, PathEndMode.InteractionCell, Danger.Some)
                && Other.CanReach(Console, PathEndMode.InteractionCell, Danger.Some)
                && Caller.CanReserve(Console) && Other.CanReserve(Console) && Caller.CanTakeOrder && Other.CanTakeOrder
                && Caller.CurJob?.def != JobDefOf.UseCommsConsole
                && !Caller.jobs.jobQueue.Any(j => j.job.def == JobDefOf.UseCommsConsole)
                && Console.GetCommTargets(Caller).Any(t => ReferenceEquals(t, Faction)), "fixture lacks fresh off-cell caller, second caller or target");
            Expect(Find.FactionManager.AllFactions.Count(f => f.Name == Faction.Name) == 1, "SKIP fixture faction name is ambiguous");
            Orders.Clear();
            Find.MainTabsRoot.SetCurrentTab(DefDatabase<MainButtonDef>.GetNamed("LW_Chronicle"), playSound: false);
            Chronicle = Find.WindowStack.WindowOfType<MainTabWindow_Chronicle>();
            Page = Field<List<ChroniclePage>>(Chronicle, "pages").OfType<Page_Factions>().Single();
            oldChronicleRect = Chronicle.windowRect;
            var window = oldChronicleRect;
            window.x = UI.screenWidth - window.width;
            Chronicle.windowRect = window;
            Chronicle.SelectPage(2);
            Page_Factions.pendingFocus = Faction.loadID; // only the cards in view are drawn
            Count("provisioned");
            Log.Message($"[LivingWorld:test] {Plan} verified stock fixture pawn={Caller.ThingID} alternate={Other.ThingID} " +
                $"console={Console.ThingID} faction={Faction.Name}/{Faction.loadID} from={Caller.Position} to={Console.InteractionCell}; fresh job queue, working stock greeting and desk");
        }

        private void EnsureClearInteractionCell()
        {
            // The common fixture permits a door on the interaction cell. Its normal door ticks are
            // outside the paused walk witness, and the route test must not wipe it.
            if (Console.InteractionCell.GetThingList(Map).All(thing => thing == Caller)) return;
            var battery = Field<Building>(radio, "battery");
            var offset = battery.Position - Console.Position;
            var consoleRotation = Console.Rotation;
            var batteryRotation = battery.Rotation;
            bool Clear(IntVec3 cell) => cell.InBounds(Map) && cell.Standable(Map) && !cell.Fogged(Map)
                && cell.GetThingList(Map).Count == 0;
            var site = GenRadial.RadialCellsAround(Console.Position, 15f, useCenter: false).FirstOrDefault(cell =>
                GenAdj.OccupiedRect(cell, consoleRotation, Console.def.size).All(Clear)
                && GenAdj.OccupiedRect(cell + offset, batteryRotation, battery.def.size).All(Clear)
                && Clear(ThingUtility.InteractionCellWhenAt(Console.def, cell, consoleRotation, Map)), IntVec3.Invalid);
            Expect(site.IsValid, "SKIP no clear site for the radio interaction cell");
            Caller.DeSpawn();
            Console.DeSpawn();
            battery.DeSpawn();
            GenSpawn.Spawn(battery, site + offset, Map, batteryRotation);
            DuringConsoleSpawn(() => GenSpawn.Spawn(Console, site, Map, consoleRotation));
            Map.powerNetManager.UpdatePowerNetsAndConnections_First();
            var network = battery.GetComp<CompPowerBattery>().PowerNet;
            Expect(network != null && network == Power.PowerNet && network.batteryComps.Count == 1
                && network.powerComps.Count == 1 && network.transmitters.All(c => c.parent == battery || c.parent == Console)
                && network.connectors.All(c => c.parent == battery || c.parent == Console), "relocated radio power network was not isolated");
            Power.PowerOn = true;
            GenSpawn.Spawn(Caller, Console.InteractionCell, Map);
        }

        internal void MoveCallerOffCell()
        {
            Caller.Position = callerCell;
            Caller.Notify_Teleported();
        }

        private string[] GreetingOptions { get; set; }

        private static string[] Options(Dialog_Negotiation greeting) => Field<DiaNode>(greeting, "curNode").options
            .Select(o => Field<string>(o, "text")).ToArray();

        internal T DuringConsoleSpawn<T>(Func<T> spawn)
        {
            SpawningConsole = true;
            try { return spawn(); }
            finally { SpawningConsole = false; }
        }

        private static (ConceptDef, bool, bool, float)[] RadioLessons()
        {
            var readout = Find.Tutor.learningReadout;
            var selected = Field<ConceptDef>(readout, "selectedConcept");
            var note = (Find.ActiveLesson.Current as Lesson_Note)?.def;
            return new[] { ConceptDefOf.OpeningComms, ConceptDefOf.BuildOrbitalTradeBeacon }
                .Select(concept => (concept, readout.IsActive(concept), concept == selected || concept == note,
                    PlayerKnowledgeDatabase.GetKnowledge(concept))).ToArray();
        }

        internal bool Repainting(Window window) => window != null && Event.current?.type == EventType.Repaint
            && Find.WindowStack.currentlyDrawnWindow == window;

        private static Rect ScreenRect(Rect rect)
        {
            // The host's GUIToScreenPoint adds group offsets after scaling. Anchor to the
            // repaint pointer in both spaces so nested window and scroll offsets are scaled.
            Vector2 screenMouse = Input.mousePosition;
            screenMouse.y = Screen.height - screenMouse.y;
            float scale = Prefs.UIScale;
            return new Rect(screenMouse + (rect.position - Event.current.mousePosition) * scale, rect.size * scale);
        }
        private static Rect ScreenBounds => new(0, 0, Screen.width, Screen.height);
        private static bool Contains(Rect outer, Rect inner) => inner.xMin >= outer.xMin && inner.yMin >= outer.yMin
            && inner.xMax <= outer.xMax && inner.yMax <= outer.yMax;

        internal void BeginPicker(Rect outRect, Rect viewRect)
        {
            var window = Find.WindowStack.currentlyDrawnWindow;
            if (window == null || !IsPicker(window) || !Repainting(window)) return;
            picker = window;
            CallerAt = OtherAt = null;
            pickerTitle = null;
            pickerRows = null;
            if (viewRect.height > outRect.height)
            {
                var scrollbar = GUI.skin.verticalScrollbar;
                outRect.width -= scrollbar.fixedWidth + scrollbar.margin.left;
            }
            pickerView = ScreenRect(outRect);
        }

        internal void BeginCards(Rect rect)
        {
            PageRepaints++;
            cardView = ScreenRect(rect);
            exactCard = cardNameVisible = sawAction = sawDiplomacy = enabled = false;
            DisabledPowerPainted = false;
            nameAt = null;
        }

        internal void EndCards()
        {
            CardPainted = cardNameVisible;
            if (!CardPainted && nameAt.HasValue)
            {
                var scroll = Traverse.Create(Page).Field("scroll");
                var position = scroll.GetValue<Vector2>();
                position.y += (nameAt.Value.y - cardView.yMin) / Prefs.UIScale - 8f;
                scroll.SetValue(position);
            }
        }

        internal void Label(Rect rect, string label)
        {
            if (Repainting(Chronicle))
            {
                if (Text.Font == GameFont.Medium)
                {
                    exactCard = label == Faction?.Name;
                    cardNames.Add(label);
                    if (exactCard)
                    {
                        Rect bounds = ScreenRect(rect);
                        nameAt = bounds.position;
                        cardNameVisible = Contains(cardView, bounds);
                    }
                }
                if (label == NoPower && exactCard && Contains(cardView, ScreenRect(rect))) DisabledPowerPainted = true;
            }
            if (Repainting(picker) && label == Title && InPickerViewport(rect)
                && Text.CalcHeight(label, rect.width) <= rect.height) pickerTitle = label;
        }

        private static bool IsPicker(Window window) => window.GetType().DeclaringType == typeof(Page_Factions);

        internal void Button(Rect rect, string label, bool active)
        {
            if (Repainting(Chronicle) && exactCard && Contains(cardView, ScreenRect(rect)))
            {
                if (label == Call)
                {
                    var bounds = ScreenRect(rect);
                    (sawAction, enabled, CardAt) = (true, active, new Vector2(bounds.xMax - 6f, bounds.center.y));
                }
                if (label == "LW_Dipl_Button".Translate().Resolve() && active) sawDiplomacy = true;
            }
            if (Repainting(picker) && active)
            {
                bool caller = label == PawnLabel(Caller), other = label == PawnLabel(Other);
                if (!caller && !other) return;
                var measured = Text.CalcHeight(label, rect.width);
                var bounds = ScreenRect(rect);
                pickerRows += $" [{label} bounds={bounds} textHeight={measured:F1}]";
                if (!InPickerViewport(rect) || measured > rect.height
                    || (rect.height < 2f * Text.LineHeight && Text.CalcSize(label).x > rect.width)) return;
                if (caller) CallerAt = bounds.center;
                if (other) OtherAt = bounds.center;
            }
        }

        private bool InPickerViewport(Rect rect)
        {
            Rect bounds = ScreenRect(rect);
            return Contains(ScreenBounds, bounds) && Contains(pickerView, bounds);
        }

        internal void AssertEnabledAction()
        {
            Log.Message($"[LivingWorld:test] {Plan} exact card repaint {Faction.Name}/{Faction.loadID}; entering enabled Call on radio assertion");
            Expect(sawAction && enabled, "enabled Call on radio missing on the verified faction card");
            Expect(sawDiplomacy, "legacy Diplomacy button missing on the verified faction card");
            Expect(CardAt.x > Screen.width * .9f, "radio test click did not originate near the screen edge");
        }

        internal void AssertPicker() => Expect(PickerReady && CallerAt != OtherAt
            && Find.WindowStack.GetsInput(picker) && Orders.Count == 0,
            $"picker lacked a bounded title, distinct duplicate names or zero-order opening: {PaintState}");

        internal void Click(Vector2 point) => click = (new Vector2(point.x, Screen.height - point.y), true);

        internal void SendClick()
        {
            if (click is not { } command) return;
            InputSystem.QueueMouseButton(0, command.pressed, command.point);
            click = command.pressed ? (command.point, false) : null;
        }

        internal void AssertOrderAndGreeting()
        {
            Expect(Orders.Count == 1 && Orders[0].pawn == Caller && Caller.CurJob == Orders[0].job
                && Orders[0].job.targetA.Thing == Console && ReferenceEquals(Orders[0].job.commTarget, Faction),
                "choice did not issue exactly one fresh stock order for the exact pawn, console and faction");
            var from = Caller.Position;
            var clock = Find.TickManager;
            int initialTick = clock.TicksGame;
            try
            {
                for (int i = 1; i <= 900 && Find.WindowStack.WindowOfType<Dialog_Negotiation>() == null; i++)
                {
                    clock.DebugSetTicksGame(initialTick + i);
                    Map.pathFinder.PathFinderTick();
                    Caller.pather.PatherTick();
                    Caller.stances.StanceTrackerTick();
                    Caller.jobs.JobTrackerTick();
                }
            }
            finally { clock.DebugSetTicksGame(initialTick); }
            var greeting = Find.WindowStack.WindowOfType<Dialog_Negotiation>();
            Expect(from != Console.InteractionCell && Caller.Position == Console.InteractionCell,
                $"stock caller moved from {from} to {Caller.Position}, expected {Console.InteractionCell}, " +
                $"job={Caller.CurJob?.def} moving={Caller.pather.Moving} stance={Caller.stances.curStance.GetType().Name} " +
                $"stance target={(Caller.stances.curStance as Stance_Busy)?.focusTarg} " +
                $"next cell cost={Field<float>(Caller.pather, "nextCellCostLeft"):F1}");
            Expect(greeting != null && Field<Pawn>(greeting, "negotiator") == Caller && RadioGreeting == greeting
                && ReferenceEquals(Field<ICommunicable>(greeting, "commTarget"), Faction),
                "stock walk did not open a radio greeting for the exact caller and faction");
            string[] options = Options(greeting);
            Expect(options.SequenceEqual(GreetingOptions) && radio.Shortcut(greeting) != null
                && options.Contains("(" + "Disconnect".Translate() + ")"),
                $"radio greeting options changed from [{string.Join(", ", GreetingOptions)}] to [{string.Join(", ", options)}]");
            greeting.Close(doCloseSound: false);
            if (Caller.CurJob == Orders[0].job) Caller.jobs.EndCurrentJob(JobCondition.Succeeded, startNewJob: false);
            Log.Message($"[LivingWorld:test] {Plan} deliberate UI attempts=1 jobs=1 greetings=1 desks=1");
        }

        internal void Count(string phase)
        {
            var stock = Map.listerBuildings.AllBuildingsColonistOfDef(ThingDefOf.CommsConsole)
                .OfType<Building_CommsConsole>().Where(c => c.GetType() == typeof(Building_CommsConsole)
                    && c.Spawned && c.OccupiedRect().Any(cell => cell.InBounds(Map) && !cell.Fogged(Map))).ToList();
            var powered = stock.Where(c => c.GetComp<CompPowerTrader>()?.PowerOn == true && c.CanUseCommsNow).ToList();
            var pairs = (from c in powered from pawn in Map.mapPawns.FreeColonistsSpawned
                where pawn.CanTakeOrder && pawn.Awake() && !pawn.InMentalState && FloatMenuMakerMap.ShouldGenerateFloatMenuForPawn(pawn).Accepted
                    && pawn.health.capacities.CapableOf(PawnCapacityDefOf.Talking) && !c.IsForbidden(pawn)
                    && pawn.CanReach(c, PathEndMode.InteractionCell, Danger.Some) && pawn.CanReserve(c)
                select (c, pawn)).ToList();
            Log.Message($"[LivingWorld:test] {Plan} {phase} stock={stock.Count} powered={powered.Count} " +
                $"operators={pairs.Select(p => p.pawn).Distinct().Count()} pairs={pairs.Count} targets={pairs.FirstOrDefault().c?.GetCommTargets(pairs[0].pawn).Count() ?? 0} ordinary calls=unmeasured");
            if (phase == "disabled") Expect(powered.Count == 0, "a powered stock console remains after cutting fixture power");
        }

        public void Dispose()
        {
            Active = null;
            if (click is { pressed: false } command) InputSystem.QueueMouseButton(0, false, command.point);
            InputSystem.QueueMouseMove(oldMouse);
            picker?.Close(doCloseSound: false);
            Find.WindowStack.WindowOfType<Dialog_Negotiation>()?.Close(doCloseSound: false);
            Pawn caller = Caller, other = Other;
            Building_CommsConsole console = Console;
            radio.Dispose();
            DiscardFixturePawn(caller);
            DiscardFixturePawn(other);
            if (homeArea != null)
                foreach (var cell in Map.areaManager.Home.ActiveCells.Where(c => !homeArea.Contains(c)).ToArray())
                    Map.areaManager.Home[cell] = false;
            if (Chronicle != null)
            {
                Chronicle.windowRect = oldChronicleRect;
                if (Chronicle.IsOpen) Chronicle.Close(doCloseSound: false);
            }
            if (oldTab != null) Find.MainTabsRoot.SetCurrentTab(oldTab, playSound: false);
            if (Find.CurrentMap != oldMap) Current.Game.CurrentMap = oldMap;
            Find.TickManager.CurTimeSpeed = speed;
            Expect(console == null || console.Destroyed && !console.Spawned, "fixture console survived teardown");
            Expect(lessonsBefore == null || lessonsBefore.SequenceEqual(RadioLessons()), "fixture console changed radio lesson state");
            if (caller != null && other != null)
                Log.Message($"[LivingWorld:test] {Plan} teardown verified pawn={caller.ThingID} alternate={other.ThingID} console={console?.ThingID}; no fixture pawn or radio lesson residue");
        }
    }
}
