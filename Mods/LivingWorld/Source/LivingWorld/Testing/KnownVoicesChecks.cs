using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;
using Verse.AI;
using Verse.AI.Group;

namespace LivingWorld.Testing
{
    internal static class KnownVoicesChecks
    {
        internal static void Register()
        {
            if (AutoTest.Plan == "knownvoices") AutoTest.Checks.Add(Check);
        }

        private static IEnumerable<string> Check()
        {
            var failures = new List<string>();
            int passed = 0, executed = 0;
            bool empire = ModsConfig.IsActive("oskarpotocki.vfe.empire");
            bool hospitality = ModsConfig.IsActive("orion.hospitality");
            int expectedCases = 15 + (empire ? 1 : 0);
            void Case(string name, Action body)
            {
                executed++;
                try { body(); passed++; Log.Message($"[LivingWorld:test] known voices PASS {name}"); }
                catch (Exception e) { failures.Add($"known voices {name}: {e.Message}"); Log.Message($"[LivingWorld:test] known voices FAIL {name}: {e}"); }
            }

            Map map = Find.CurrentMap;
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            object[] selected = Find.Selector.SelectedObjectsListForReading.ToArray();
            Rand.PushState(64117);
            try
            {
                // Run arrivals and destructive checks in the discarded world, after the harness's ordinary save.
                Pawn pawn = Arrive(map, IncidentDefOf.TraderCaravanArrival, ContextKind.Trade, out IncidentContext context);
                Figure figure = Figures.Of(pawn);
                var town = (Settlement)LivingWorldComponent.WorldObjectById(context.originId);
                Lord lord = pawn.GetLord();
                Select(pawn);

                Case("first Bridge merchant's stored report and exact town", () =>
                {
                    Require(figure is { Alive: true, visits: 1, role: FigureRole.Merchant } && figure.pawn == pawn
                        && figure.homeId == town.ID && context.partyId >= 0, "Bridge arrival binding");
                    var tick = Find.TickManager;
                    int arrival = tick.TicksAbs - tick.TicksGame + context.createdTicks;
                    Require(figure.firstColonyVisitAbs == arrival && figure.lastColonyVisitAbs == arrival, "first merchant's exact arrival dates");
                    var before = (comp.IdHighWater, comp.chronicle.entries.Count, figure.visits, figure.friends.Count,
                        pawn.holdingOwner, pawn.GetLord(), WorldParty.All.Count, context.newsTold);
                    WithCard(Command(pawn), card =>
                    {
                        string home = "LW_KnownVoices_Home".Translate(figure.name, town.Label).Resolve();
                        var clock = Find.TickManager;
                        string date = GenDate.DateFullStringAt((long)clock.TicksAbs - clock.TicksGame + context.createdTicks,
                            Find.WorldGrid.LongLatOf(map.Tile));
                        string expected = context.story == (byte)HomeStory.None ? home : home + "\n\n"
                            + "LW_KnownVoices_Report".Translate(date, $"LW_KnownVoices_Story{(HomeStory)context.story}".Translate()).Resolve();
                        Require(card.text.Resolve() == expected, "wrong recorded home, story or arrival date");
                        card.buttonBAction();
                        Require(Find.WorldSelector.SingleSelectedObject == town, "wrong town selected");
                    });
                    Require(before == (comp.IdHighWater, comp.chronicle.entries.Count, figure.visits, figure.friends.Count,
                        pawn.holdingOwner, pawn.GetLord(), WorldParty.All.Count, context.newsTold), "report changed simulation state");
                    Log.Message($"[LivingWorld:test] known voices witness figure={figure.id} pawn={pawn.thingIDNumber} town={town.ID} group={lord.loadID} story={(HomeStory)context.story}");
                });

                Case("People visit dates, legacy saves and read purity", () => CheckVisitDates(comp, figure));
                Case("ruler rows, succession and narrow links", () => CheckRulerRows(comp, town));
                Case("unmet heir off the main list until they had to do with the colony", () => WithUnmetHeir(comp, CheckUnmetHeir));
                Case("links open the group at the row", () => WithUnmetHeir(comp, CheckGroupLinks));
                Case("empty main list with the group under it", () => WithUnmetHeir(comp, CheckEmptyMainList));
                Case("heir line on narrow and wide pages", () => WithUnmetHeir(comp, CheckHeirLine));
                Case("stored story and quiet fallback", () =>
                {
                    byte story = context.story;
                    try
                    {
                        foreach (HomeStory sample in new[] { HomeStory.Fair, HomeStory.KinExecuted, HomeStory.None, (HomeStory)byte.MaxValue })
                        {
                            context.story = (byte)sample;
                            string home = "LW_KnownVoices_Home".Translate(figure.name, town.Label).Resolve();
                            var command = Command(pawn);
                            bool report = sample == HomeStory.Fair || sample == HomeStory.KinExecuted;
                            string label = report ? "LW_KnownVoices_AskReport" : "LW_KnownVoices_AskHome";
                            Require(command.defaultLabel == label.Translate().Resolve(), "wrong command label");
                            WithCard(command, card =>
                            {
                                string text = card.text.Resolve();
                                if (!report) Require(text == home, "wrong stored report text");
                                else
                                {
                                    string story = $"LW_KnownVoices_Story{sample}".Translate().Resolve();
                                    Require(text.Contains(story), "wrong stored report text");
                                    if (sample == HomeStory.KinExecuted)
                                        Require(text.Contains("died in your colony's custody") && !text.Contains("executed by your colony"),
                                            $"execution or location was asserted without evidence: {text}");
                                }
                            });
                        }
                    }
                    finally { context.story = story; }
                });

                Case("stale actions", () => StaleActions(comp, pawn, lord, figure, context, town));
                Case("iterator order and multiplicity", () =>
                {
                    var first = new Command_Action();
                    var last = new Command_Action();
                    int draws = 0;
                    IEnumerable<Gizmo> Original()
                    {
                        draws++;
                        yield return first;
                        foreach (Gizmo gizmo in pawn.GetGizmos()) yield return gizmo;
                        yield return last;
                    }
                    IEnumerable<Gizmo> result = Original();
                    KnownVoices.Postfix(pawn, ref result);
                    KnownVoices.Postfix(pawn, ref result);
                    var composed = result.ToArray();
                    Require(draws == 1 && composed.First() == first && composed.Last() == last
                        && composed.OfType<KnownVoices.VisitorCommand>().Count() == 1
                        && composed.OfType<VisitorIntroductions.IntroductionCommand>().Count() == 1, "original gizmo composition");
                });
                Case("null or off-thread entry", () =>
                {
                    var command = Command(pawn);
                    IEnumerable<Gizmo> absent = null;
                    KnownVoices.Postfix(pawn, ref absent);
                    IEnumerable<Gizmo> original = Array.Empty<Gizmo>(), result = original;
                    KnownVoices.Postfix(null, ref result);
                    Require(absent == null && result == original, "null entry wrapped gizmos");
                    WithCard(command, card => AssertInert(() => Task.Run(() =>
                    {
                        KnownVoices.Postfix(pawn, ref result);
                        command.action();
                        card.buttonBAction();
                    }).GetAwaiter().GetResult()));
                    Require(result == original, "off-thread entry wrapped gizmos");
                });
                Case("missing play or map UI", () =>
                {
                    var command = Command(pawn);
                    WithCard(command, card => AssertInert(() =>
                    {
                        var root = Find.Root;
                        var playUI = (UIRoot_Play)root.uiRoot;
                        var mapUI = playUI.mapUI;
                        void CheckEntryPoints()
                        {
                            IEnumerable<Gizmo> original = Array.Empty<Gizmo>(), result = original;
                            KnownVoices.Postfix(pawn, ref result);
                            Require(result == original, "missing UI wrapped gizmos");
                            command.action();
                            card.buttonBAction();
                        }
                        try
                        {
                            root.uiRoot = null;
                            CheckEntryPoints();
                            root.uiRoot = playUI;
                            playUI.mapUI = null;
                            CheckEntryPoints();
                        }
                        finally
                        {
                            root.uiRoot = playUI;
                            playUI.mapUI = mapUI;
                        }
                    }));
                });
                if (empire) Case("Empire honors wrapper", () => VerifyEmpireGizmo(pawn));
                else Log.Message("[LivingWorld:test] known voices SKIP Empire honors wrapper: VFE Empire inactive");
                if (hospitality) Case("Hospitality guest controls", () => VerifyHospitalityGuest(map, pawn));
                else Log.Message("[LivingWorld:test] known voices SKIP Hospitality guest controls: Hospitality inactive");

                Case("native introduction and lasting acquaintance", () => CheckIntroduction(map, pawn, figure));
                if (!hospitality) Case("story-free returning traveller", () =>
                {
                    Pawn traveller = Arrive(map, IncidentDefOf.VisitorGroup, ContextKind.Visit, out var visit, trackedTraveller: true);
                    Figure tracked = Figures.Of(traveller);
                    visit.story = (byte)HomeStory.None;
                    tracked.visits = 2;
                    Select(traveller);
                    Require(!traveller.GetGizmos().OfType<KnownVoices.VisitorCommand>().Any(), "returning traveller received a first-visit report");
                    CheckIntroduction(map, traveller, tracked);
                });
                Select(pawn);
                Case("actual Prepare for Removal", () =>
                {
                    var command = Command(pawn);
                    var introduction = Introduction(pawn);
                    WithCard(command, card =>
                    {
                        LivingWorldMod.PrepareForRemoval();
                        Require(comp.preparedForRemoval, "removal preparation did not complete");
                        AssertInert(() => { command.action(); card.buttonBAction(); introduction?.action(); });
                        Require(Find.PlayLog.AllEntries.OfType<PlayLogEntry_Interaction>().All(e =>
                            Traverse.Create(e).Field("intDef").GetValue<InteractionDef>()?.defName != "LW_VisitorIntroduction"),
                            "removal left the introduction in the native log");
                    });
                });
            }
            catch (Exception e) { failures.Add($"known voices fixture: {e.Message}"); Log.Message($"[LivingWorld:test] known voices SKIP remaining: {e}"); }
            finally
            {
                Find.Selector.ClearSelection();
                foreach (object obj in selected) Find.Selector.Select(obj, playSound: false);
                Rand.PopState();
            }
            Log.Message($"[LivingWorld:test] known voices executed {executed}/{expectedCases}, passed {passed}, skipped {expectedCases - executed}");
            return failures;
        }

        private static void CheckVisitDates(LivingWorldComponent comp, Figure witnessed)
        {
            string file = Path.GetTempFileName();
            Figure sample = new() { role = witnessed.role, firstColonyVisitAbs = witnessed.firstColonyVisitAbs,
                lastColonyVisitAbs = witnessed.lastColonyVisitAbs };
            Figure Load()
            {
                Figure loaded = null;
                Scribe.loader.InitLoading(file);
                try { Scribe_Deep.Look(ref loaded, "figure"); }
                finally { Scribe.loader.FinalizeLoading(); }
                return loaded;
            }
            var roster = comp.figures;
            int now = SimClock.TicksAbs, past = now - GenDate.TicksPerDay;
            string First(int tick) => "LW_People_FirstVisit".Translate(GenDate.DateFullStringAt(tick, Vector2.zero)).Resolve();
            string Last(int tick) => "LW_People_LastVisit".Translate(GenDate.DateFullStringAt(tick, Vector2.zero)).Resolve();
            var page = new Page_People();
            Page_People.PersonRow Row(float width = 210f) => page.Layout(new Rect(0f, 0f, width, 300f), comp).rows.Single();
            try
            {
                comp.figures = new() { witnessed };
                string datedAge = "LW_People_VisitWithAge".Translate(First(sample.firstColonyVisitAbs), witnessed.pawn.ageTracker.AgeBiologicalYears).Resolve();
                var unchangedAge = WarHistoryChecks.CaptureReadState(comp);
                var living = Row();
                Require(living.VisitHistory == datedAge && living.Equals(Row()) && unchangedAge(),
                    "a living visitor's date must show their current biological age without changing state");
                Scribe.saver.InitSaving(file, "Block");
                try { Scribe_Deep.Look(ref sample, "figure"); }
                finally { Scribe.saver.FinalizeSaving(); }
                var loaded = Load();
                comp.figures = new() { loaded };
                Require(loaded.lastColonyVisitAbs == sample.lastColonyVisitAbs && Row().VisitHistory == First(sample.firstColonyVisitAbs),
                    "a witnessed visit did not round-trip as one date");
                File.WriteAllText(file, "<Block><figure><visits>2</visits></figure></Block>");
                loaded = Load();
                comp.figures = new() { loaded };
                Require(loaded.firstColonyVisitAbs == -1 && loaded.lastColonyVisitAbs == -1 && Row().VisitHistory == null, "legacy defaults");
                float quietHeight = Row().Bounds.height;
                loaded.lastColonyVisitAbs = now;
                Require(Row().VisitHistory == Last(now), "legacy return must show last visit alone");
                loaded.firstColonyVisitAbs = past;
                loaded.status = FigureStatus.Dead; // Detached, with no pawn reference.
                var unchanged = WarHistoryChecks.CaptureReadState(comp);
                var queues = AccessTools.FieldRefAccess<IncidentQueue, List<QueuedIncident>>(Find.Storyteller.incidentQueue, "queuedIncidents");
                var mail = AccessTools.FieldRefAccess<LetterStack, List<Letter>>(Find.LetterStack, "letterQueue");
                var (queued, letters, friends) = (queues.ToArray(), mail.ToArray(), loaded.friends?.ToArray());
                var dated = Row();
                var wide = Row(960f);
                Require(dated.VisitHistory == First(past) + "\n" + Last(now) && dated.Equals(Row())
                    && dated.Bounds.height > wide.Bounds.height && dated.Bounds.height > quietHeight, "two equal reads must fit the narrow row");
                var (status, visits, pin) = Page_People.FigureControls(dated.Bounds, loaded.role);
                Require(new[] { status, visits, pin, dated.VisitBounds }.All(rect => rect.width > 0 && rect.height > 0
                    && rect.xMin >= dated.Bounds.xMin && rect.xMax <= dated.Bounds.xMax
                    && rect.yMin >= dated.Bounds.yMin && rect.yMax <= dated.Bounds.yMax)
                    && !status.Overlaps(visits) && !status.Overlaps(pin) && !visits.Overlaps(pin)
                    && status.yMax <= dated.VisitBounds.yMin, "status, visit count, date text and pin must fit the narrow row");
                Require(wide.VisitBounds.yMin - wide.Bounds.ContractedBy(6f).yMin >= 52f, "dates must leave room for a wrapped deed");
                Require(unchanged() && queues.SequenceEqual(queued) && mail.SequenceEqual(letters)
                    && comp.figures is [var only] && only == loaded && loaded.firstColonyVisitAbs == past && loaded.lastColonyVisitAbs == now
                    && loaded.status == FigureStatus.Dead && loaded.pawn == null && loaded.visits == 2
                    && (friends == null ? loaded.friends == null : loaded.friends.SequenceEqual(friends)), "People reads changed state");
                var world = comp.world;
                try { comp.world = null; Require(Row().VisitHistory == null, "stale world exposed dates"); }
                finally { comp.world = world; }
                loaded.lastColonyVisitAbs = now + 1;
                Require(Row().VisitHistory == First(past), "future last date");
                loaded.lastColonyVisitAbs = past - 1;
                Require(Row().VisitHistory == First(past), "reversed dates");
                (loaded.firstColonyVisitAbs, loaded.lastColonyVisitAbs) = (0, 1);
                Require(Row().VisitHistory == First(0), "tick zero and same-day visit");
            }
            finally { comp.figures = roster; File.Delete(file); }
        }

        internal static Pawn Arrive(Map map, IncidentDef def, ContextKind kind, out IncidentContext context, bool trackedTraveller = false)
        {
            Require(map is { IsPlayerHome: true } && LivingWorldComponent.Instance is { historyDone: true },
                "needs a live home and finished history");
            bool trade = kind == ContextKind.Trade;
            (Pawn pawn, IncidentContext arrival) LiveArrival()
            {
                foreach (Lord lord in map.lordManager.lords)
                {
                    IncidentContext arrival = Bridge.ContextOf(lord);
                    if (arrival?.kind != kind || arrival.partyId < 0 || lord.faction.HostileTo(Faction.OfPlayer)) continue;
                    Pawn pawn = lord.ownedPawns.FirstOrDefault(p => p.Spawned && !p.Downed && p.GetPosture() == PawnPosture.Standing
                        && p.RaceProps.Humanlike && SocialInteractionUtility.CanInitiateInteraction(p)
                        && (Figures.Of(p) is Figure f ? f.homeId == arrival.originId && (trade
                            ? f is { role: FigureRole.Merchant, visits: 1 } : trackedTraveller && f.role == FigureRole.Traveller)
                            : !trade && !trackedTraveller));
                    if (pawn != null) return (pawn, arrival);
                }
                return default;
            }

            // BridgeChecks dispatches real incidents during the run. Reuse those arrivals or finish an inbound leg.
            var found = LiveArrival();
            if (found.pawn == null)
            {
                var party = WorldParty.All.FirstOrDefault(p => p.deferredDef == def && p.deferredParms?.target == map
                    && p.Faction != null && !p.Faction.HostileTo(Faction.OfPlayer));
                Require(party != null, $"needs a live arrival or inbound Bridge party for {kind}");
                AccessTools.Method(typeof(WorldParty), "Arrive").Invoke(party, null);
                found = LiveArrival();
                Require(found.arrival?.partyId == party.ID, $"{kind} did not deliver an eligible pawn in its exact group");
            }
            context = found.arrival;
            return found.pawn;
        }

        internal static Command_Action Introduction(Pawn pawn) => pawn.GetGizmos().OfType<Command_Action>()
            .SingleOrDefault(c => c.defaultLabel == "Introduce colonist…");

        internal static Pawn PositionForIntroduction(Map map, Pawn visitor, bool wake = false)
        {
            foreach (Pawn colonist in map.mapPawns.FreeColonistsSpawned.OrderByDescending(p => p.Awake()))
            {
                if (colonist.Name == null || colonist.Downed || colonist.Drafted || colonist.InMentalState
                    || colonist.interactions == null || colonist.interactions.InteractedTooRecentlyToInteract()
                    || Figures.Of(visitor).friends.Contains(colonist.thingIDNumber)) continue;
                if (wake && !colonist.Awake()) RestUtility.WakeUp(colonist, startNewJob: false);
                if (!SocialInteractionUtility.CanInitiateInteraction(colonist)) continue;
                foreach (IntVec3 cell in GenAdj.CellsAdjacent8Way(colonist))
                {
                    if (!cell.InBounds(map) || !cell.Standable(map) || cell.GetFirstPawn(map) != null
                        || !SocialInteractionUtility.IsGoodPositionForInteraction(colonist.Position, cell, map)) continue;
                    visitor.Position = cell;
                    Require(colonist.interactions.CanInteractNowWith(visitor), "native pair eligibility fixture");
                    return colonist;
                }
            }
            throw new InvalidOperationException("no nearby cell for a native-eligible unacquainted colonist");
        }

        internal static FloatMenuOption OpenIntroduction(Pawn visitor, Pawn colonist, out FloatMenu menu)
        {
            menu = null;
            Command_Action command = Introduction(visitor);
            Require(command is { Disabled: false }, "the selected visitor has no enabled introduction");
            var stack = Find.WindowStack;
            var previous = stack.Windows.OfType<FloatMenu>().ToArray();
            command.action();
            menu = stack.Windows.OfType<FloatMenu>().LastOrDefault(m => !previous.Contains(m));
            var choices = menu == null ? null : Traverse.Create(menu).Field("options").GetValue<List<FloatMenuOption>>();
            var option = choices?.SingleOrDefault(o => o.Label == colonist.LabelShort);
            Require(option is { Disabled: false }, "the nearby colonist is missing from the picker");
            return option;
        }

        private static void CheckTraderCombat(Pawn visitor, Pawn colonist, ref FloatMenu menu)
        {
            Job job = visitor.CurJob;
            Thing target = visitor.mindState.enemyTarget;
            Faction enemy = Find.FactionManager.AllFactionsListForReading.First(f => !f.IsPlayer && f.HostileTo(visitor.Faction));
            Pawn threat = TestPeople.New(PawnKindDefOf.Colonist, enemy);
            try
            {
                Map map = visitor.Map;
                GenSpawn.Spawn(threat, CellFinder.RandomClosewalkCellNear(visitor.Position, map, 8, c => c.GetFirstPawn(map) == null), map);
                visitor.jobs.curJob = JobMaker.MakeJob(JobDefOf.Wait_Combat);
                visitor.mindState.enemyTarget = null;
                var option = OpenIntroduction(visitor, colonist, out menu);
                visitor.mindState.enemyTarget = threat;
                Require(Introduction(visitor) == null, "active combat with a third faction offered an introduction");
                option.Chosen(false, menu);
            }
            finally
            {
                if (menu != null) Find.WindowStack.TryRemove(menu, doCloseSound: false);
                visitor.jobs.curJob = job;
                visitor.mindState.enemyTarget = target;
                threat.Destroy();
            }
        }

        private static int skippedGreetings;

        private static bool SkipGreeting(ref bool __result)
        {
            skippedGreetings++;
            __result = true;
            return false;
        }

        private static void CheckSkippedGreeting(FloatMenu menu, FloatMenuOption option)
        {
            var harmony = new Harmony("urekd.livingworld.test.introduction");
            var originalMethod = AccessTools.Method(typeof(Pawn_InteractionsTracker), nameof(Pawn_InteractionsTracker.TryInteractWith));
            var probe = AccessTools.Method(typeof(KnownVoicesChecks), nameof(SkipGreeting));
            skippedGreetings = 0;
            harmony.Patch(originalMethod, prefix: new HarmonyMethod(probe));
            try
            {
                option.Chosen(false, menu);
                Require(skippedGreetings == 1, "skipped-original probe did not intercept one greeting");
            }
            finally { harmony.Unpatch(originalMethod, probe); }
        }

        private static void CheckIntroduction(Map map, Pawn visitor, Figure figure)
        {
            IntVec3 original = visitor.Position;
            Pawn colonist = PositionForIntroduction(map, visitor, wake: true);
            var comp = LivingWorldComponent.Instance;
            var before = (comp.IdHighWater, comp.chronicle.Revision, figure.visits, visitor.Faction.PlayerGoodwill, visitor.Faction.PlayerRelationKind);
            int logCount = Find.PlayLog.AllEntries.Count, friends = figure.friends.Count;
            FloatMenu menu = null;
            try
            {
                var option = OpenIntroduction(visitor, colonist, out menu);
                Find.WindowStack.TryRemove(menu, doCloseSound: false);
                option.Chosen(false, menu);
                option = OpenIntroduction(visitor, colonist, out menu);
                IntVec3 nearby = visitor.Position;
                visitor.Position = !original.InHorDistOf(colonist.Position, 6f) ? original : map.AllCells.First(c => c.Standable(map)
                    && !c.InHorDistOf(colonist.Position, 6f) && c.GetFirstPawn(map) == null);
                option.Chosen(false, menu);
                visitor.Position = nearby;
                Find.WindowStack.TryRemove(menu, doCloseSound: false);

                if (figure.role == FigureRole.Merchant) CheckTraderCombat(visitor, colonist, ref menu);
                option = OpenIntroduction(visitor, colonist, out menu);
                var tracker = visitor.interactions;
                try
                {
                    visitor.interactions = null;
                    Require(Introduction(visitor) == null, "visitor without an interaction tracker offered an introduction");
                    option.Chosen(false, menu);
                }
                finally { visitor.interactions = tracker; }
                CheckSkippedGreeting(menu, option);
                Require(Find.PlayLog.AllEntries.Count == logCount && figure.friends.Count == friends, "an invalid or skipped choice greeted the visitor");

                var addedIds = Enumerable.Range(-8, VisitorIntroductions.MaxAcquaintances - friends).ToArray();
                figure.friends.AddRange(addedIds);
                Require(Introduction(visitor) is { Disabled: true }, "full acquaintance list must disable introduction");
                figure.friends.RemoveRange(friends, addedIds.Length);
                option.Chosen(false, menu);
                Require(Find.PlayLog.AllEntries.FirstOrDefault() is PlayLogEntry_Interaction entry
                    && entry.Concerns(colonist) && entry.Concerns(visitor) && Find.PlayLog.AllEntries.Count == logCount + 1
                    && colonist.interactions.LastInteractionDef?.defName == "LW_VisitorIntroduction", "native greeting did not log the pair");
                Require(figure.friends.Count == friends + 1 && figure.friends.Count(id => id == colonist.thingIDNumber) == 1,
                    "native greeting did not record exactly one acquaintance");
                option.Chosen(false, menu);
                Find.WindowStack.TryRemove(menu, doCloseSound: false);
                Require(Find.PlayLog.AllEntries.Count == logCount + 1 && figure.friends.Count == friends + 1, "replayed choice greeted twice");
                Require(before == (comp.IdHighWater, comp.chronicle.Revision, figure.visits, visitor.Faction.PlayerGoodwill, visitor.Faction.PlayerRelationKind),
                    "introduction changed Chronicle, IDs, visit counts or goodwill");
                if (figure.role == FigureRole.Traveller)
                {
                    visitor.DeSpawn();
                    CheckDepartedPeopleRow(map, figure, colonist, comp);
                }
            }
            finally
            {
                if (menu != null) Find.WindowStack.TryRemove(menu, doCloseSound: false);
                if (visitor.Spawned) visitor.Position = original;
            }
        }

        private static void CheckDepartedPeopleRow(Map map, Figure figure, Pawn colonist, LivingWorldComponent comp)
        {
            // Keep the caravan in the discarded world so removal also sees the off-map colonist.
            colonist.DeSpawn();
            Caravan caravan = RoadChecks.MakeCaravan(map.Tile, colonist);
            Require(caravan.Spawned && caravan.ContainsPawn(colonist) && !colonist.Spawned, "needs the acquaintance aboard a player caravan");
            var page = new Page_People();
            page.ScrollToFigure(figure.id);
            var row = page.Layout(new Rect(0f, 0f, 960f, 540f), comp).rows.Single(r => r.Figure == figure);
            string expected = "LW_Inspect_Knows".Translate(colonist.LabelShort).Resolve();
            Require(row.Acquaintances == (expected, expected), "visible People row lost the caravan acquaintance after departure");
        }

        private static void CheckRulerRows(LivingWorldComponent comp, Settlement town)
        {
            Faction faction = town.Faction;
            FactionState state = comp.factionStates.FirstOrDefault(s => s.faction == faction);
            Pawn leader = faction?.leader;
            Require(state != null && leader?.Name != null, "ruler fixture needs a live faction and a named ruler");
            int oldLeaderId = state.lastLeaderThingId;
            string oldLeaderName = state.lastLeaderName;
            state.lastLeaderThingId = leader.thingIDNumber;
            state.lastLeaderName = leader.Name.ToStringFull;
            try
            {
                var log = new ChronicleLog();
                var old = new ChronicleEntry { id = 1, ticksAbs = 100, defName = "LW_LeaderChanged", factionA = faction.loadID, text = "old ruler" };
                var current = new ChronicleEntry { id = 2, ticksAbs = 200, defName = "LW_LeaderChanged", factionA = faction.loadID, text = leader.Name.ToStringFull + " rules" };
                log.entries.Add(old);
                log.entries.Add(current);
                log.Revision = 2;
                var page = new Page_People();
                Require(!Traverse.Create(page).Field("rulersOpen").GetValue<bool>(), "ruler group must start folded");
                var before = (comp.figures.Count, comp.IdHighWater, comp.chronicle.entries.Count, comp.chronicle.Revision);
                List<Page_People.RulerRow> rows = page.RulerRows(comp, log);
                Page_People.RulerRow row = rows.SingleOrDefault(r => r.State == state);
                Require(row != null && row.Person == leader && row.Since == current, "current ruler or matching succession missing");
                CompSettlementLife expectedHome = ChroniclePage.LiveSettlements()
                    .Where(life => life.Settlement?.Faction == faction)
                    .OrderByDescending(life => life.population).FirstOrDefault();
                Settlement seat = Houses.For(state) is { } house ? ChroniclePage.LiveSettlements().Select(life => life.Settlement).FirstOrDefault(s => s?.ID == house.seatId && s.Faction == faction) : null;
                Require(row.Home == (seat ?? expectedHome?.Settlement), "ruler home is not the seat of the house (without one: the largest live town)");
                var after = (comp.figures.Count, comp.IdHighWater, comp.chronicle.entries.Count, comp.chronicle.Revision);
                Require(before == after, "ruler read changed IDs, figures or the live chronicle");

                log.entries.Add(new ChronicleEntry { id = 3, ticksAbs = 300, defName = "LW_LeaderChanged", factionA = faction.loadID, text = "another ruler" });
                log.Revision++;
                Page_People.RulerRow stale = new Page_People().RulerRows(comp, log).SingleOrDefault(r => r.State == state);
                Require(stale != null && stale.Since == null, "a later succession for another ruler was attributed to this one");

                foreach (float width in new[] { 640f, 960f, 1280f })
                {
                    float contentWidth = width - 16f;
                    float height = Page_People.RulerRowHeight(contentWidth);
                    var hits = Page_People.RulerHitRects(new Rect(0f, 0f, contentWidth, height), contentWidth);
                    Require(hits.person.width > 0f && hits.home.width > 0f
                        && hits.person.yMax <= height && hits.home.yMax <= height
                        && (hits.person.xMax <= hits.home.x || hits.person.yMax <= hits.home.y),
                        $"ruler links overlap at {width} pixels");
                }
            }
            finally
            {
                state.lastLeaderThingId = oldLeaderId;
                state.lastLeaderName = oldLeaderName;
            }
        }

        /// <summary>The last ruler of the group whose heir the colony never met, with a roster of that heir and one stranger without a pawn
        /// (a portrait needs a window).</summary>
        private static void WithUnmetHeir(LivingWorldComponent comp, Action<LivingWorldComponent, FactionState, Figure, Figure> check)
        {
            Houses.Reconcile(comp);
            Figure HeirOf(FactionState fs) => Houses.For(fs) is { } house && Houses.HeirAlive(comp, house) ? house.HeirFigure(comp) : null;
            FactionState state = new Page_People().RulerRows(comp).Select(row => row.State).LastOrDefault(fs => HeirOf(fs) is { visits: 0, deeds.Count: 0 } h
                && h.pawn != fs.faction.leader && !h.pawn.Spawned && !Follows.Is(FollowKind.Figure, h.id) && Houses.For(fs).SeatLine(comp).Contains(h.name));
            Require(state != null, "no house with an heir the colony never met");
            Figure heir = HeirOf(state);
            var stranger = new Figure { id = -7, name = "Nera Flint", role = FigureRole.Traveller, factionId = state.factionId, homeName = "Hollowfall" };
            var (roster, log, font) = (comp.figures, comp.chronicle, Text.Font);
            try
            {
                Text.Font = GameFont.Small;
                comp.figures = new List<Figure> { heir, stranger };
                check(comp, state, heir, stranger);
            }
            finally
            {
                (comp.figures, comp.chronicle, Text.Font) = (roster, log, font);
                heir.visits = 0;
                heir.deeds.Clear();
                if (Follows.Is(FollowKind.Figure, heir.id)) Follows.Toggle(FollowKind.Figure, heir.id, heir.name);
            }
        }

        private static bool InMainList(LivingWorldComponent comp, Figure figure) =>
            new Page_People().Layout(new Rect(0f, 0f, 960f, 100000f), comp).rows.Any(row => row.Figure == figure);

        private static void CheckUnmetHeir(LivingWorldComponent comp, FactionState state, Figure heir, Figure stranger)
        {
            var unchanged = WarHistoryChecks.CaptureReadState(comp);
            Require(!InMainList(comp, heir), "an heir nobody met stands among the people you know");
            Require(InMainList(comp, stranger), "somebody who is no heir left the list");
            Require(unchanged(), "reading the list changed state");

            heir.visits = 1;
            Require(InMainList(comp, heir), "an heir who came to the colony is not in the list");
            heir.visits = 0;

            Require(Follows.Toggle(FollowKind.Figure, heir.id, heir.name) && InMainList(comp, heir), "a followed heir is not in the list");
            Require(Follows.Toggle(FollowKind.Figure, heir.id, heir.name) && !InMainList(comp, heir), "an heir no longer followed stayed in the list");

            var deed = new ChronicleEntry { id = 1, ticksAbs = 100, defName = "LW_FigureDied", text = "a deed" };
            comp.chronicle = new ChronicleLog { entries = new() { deed } };
            heir.deeds.Add(deed.id);
            Require(!InMainList(comp, heir), "a deed far from the colony put the heir in the list");
            deed.involvesPlayer = true;
            Require(InMainList(comp, heir), "an heir with a deed at the colony is not in the list");
            heir.deeds.Clear();

            var guest = heir.pawn.guest;
            var host = AccessTools.Field(typeof(Pawn_GuestTracker), "hostFactionInt");
            object oldHost = host.GetValue(guest);
            try
            {
                host.SetValue(guest, Faction.OfPlayer);
                Require(InMainList(comp, heir), "a captive or guest of the colony is not in the list");
            }
            finally { host.SetValue(guest, oldHost); }
        }

        private static List<(string kind, Rect rect, string text)> Drawn(Page_People page)
        {
            using var spy = new UiTour.ProfileGuiSpy();
            spy.Render(() => page.Draw(new Rect(0f, 0f, 962f, 604f))); // the page at 1280x720
            return spy.Events.ToList();
        }

        private static string HeirLine(Figure heir) => "LW_People_RulerHeir".Translate(heir.name.Named("NAME")).Resolve().Truncate(400f);

        /// <summary>The group is open, the label stands in the part of it on view, and its person carries the mark.</summary>
        private static void RequireShown(Page_People page, int figureId, Predicate<string> label, string what)
        {
            var drawn = Drawn(page);
            var fields = Traverse.Create(page);
            float top = fields.Field("rulerScroll").GetValue<Vector2>().y;
            Require(fields.Field("rulersOpen").GetValue<bool>(), what + " left the group folded");
            Require(fields.Field("markedFigure").GetValue<int>() == figureId, what + " marked nobody");
            int at = drawn.FindIndex(e => e.kind == "label" && e.text != null && label(e.text));
            Require(at >= 0, what + " drew no row of theirs in the group");
            Rect rect = drawn[at].rect;
            Require(rect.yMin >= top && rect.yMax <= top + 160f, $"{what} scrolled to {top}, the row stands at {rect.yMin}");
        }

        private static void CheckGroupLinks(LivingWorldComponent comp, FactionState state, Figure heir, Figure stranger)
        {
            Pawn ruler = state.faction.leader;
            var page = new Page_People();
            page.ScrollToFigure(heir.id);
            RequireShown(page, heir.id, text => text == HeirLine(heir), "a link to an unmet heir");

            // Somebody who inherited: the figure of the former heir is the ruler's own.
            if (!ruler.Spawned && ruler.HostFaction == null && state.rulerFriends.Count == 0)
            {
                var risen = new Figure { id = -8, name = ruler.Name.ToStringFull, role = FigureRole.Heir, status = FigureStatus.Retired, pawn = ruler, factionId = state.factionId };
                comp.figures.Add(risen);
                page = new Page_People();
                page.ScrollToFigure(risen.id);
                RequireShown(page, risen.id, text => text.StartsWith(ruler.Name.ToStringFull, StringComparison.Ordinal), "a link to a ruler");
                comp.figures.Remove(risen);
            }
            else Log.Message("[LivingWorld:test] known voices SKIP link to a ruler: the colony has met this one");

            // An heir without a row in the group: the list takes them in until the page is opened anew.
            var fallen = new Figure { id = -9, name = "Oda Flint", role = FigureRole.Heir, status = FigureStatus.Retired, factionId = state.factionId };
            comp.figures.Add(fallen);
            page = new Page_People();
            bool Listed() => Drawn(page).Any(e => e.kind == "label" && e.text == fallen.name);
            Require(!Listed(), "a former heir nobody met stands in the list");
            page.ScrollToFigure(fallen.id);
            Require(Listed(), "a link to a former heir ended on a page without them");
            page.OnOpen();
            Require(!Listed(), "the former heir stayed in the list after the page was opened anew");
            comp.figures.Remove(fallen);

            // The town page's and the faction card's own lines, through the window they open.
            var seat = LivingWorldComponent.WorldObjectById(Houses.For(state).seatId) as Settlement;
            bool ToHeir(ProfileLine line) => line.target == ProfileTargetKind.Person && line.targetId == heir.id;
            ProfileLine fromTown = TownTale.Sections(comp, TownStory.Read(comp, seat.Tile)).SelectMany(section => section.lines).FirstOrDefault(ToHeir);
            ProfileLine fromCard = FactionProfile.Build(comp, state.faction).People.FirstOrDefault(ToHeir);
            Require(fromTown != null && fromCard != null, $"no link to the heir on the town page ({fromTown != null}) or the faction card ({fromCard != null})");
            MainButtonDef open = Find.MainTabsRoot.OpenTab, tab = DefDatabase<MainButtonDef>.GetNamed("LW_Chronicle");
            var window = (MainTabWindow_Chronicle)tab.TabWindow;
            var fields = Traverse.Create(window);
            int current = fields.Field("current").GetValue<int>();
            page = fields.Field("pages").GetValue<List<ChroniclePage>>().OfType<Page_People>().Single();
            var folded = Traverse.Create(page).Field("rulersOpen");
            bool wasOpen = folded.GetValue<bool>();
            try
            {
                Find.MainTabsRoot.SetCurrentTab(tab, playSound: false);
                foreach (var (line, what) in new[] { (fromTown, "the town page's link"), (fromCard, "the faction card's link") })
                {
                    folded.SetValue(false);
                    window.SelectPage(0);
                    Require(Dialog_FactionProfile.Activate(line) && window.IsShowing(page), what + " did not open the People page");
                    RequireShown(page, heir.id, text => text == HeirLine(heir), what);
                }
            }
            finally
            {
                folded.SetValue(wasOpen);
                window.SelectPage(current);
                Find.MainTabsRoot.SetCurrentTab(open, playSound: false);
            }
        }

        private static void CheckEmptyMainList(LivingWorldComponent comp, FactionState state, Figure heir, Figure stranger)
        {
            comp.figures.Remove(stranger);
            string hint = "LW_People_EmptyHint".Translate().Resolve(), title = "LW_People_Rulers".Translate().Resolve();
            var page = new Page_People();
            foreach (bool open in new[] { false, true })
            {
                Traverse.Create(page).Field("rulersOpen").SetValue(open);
                var drawn = Drawn(page);
                var hints = drawn.Where(e => e.kind == "label" && e.text == hint).ToList();
                var titles = drawn.Where(e => e.kind == "label" && e.text != null && e.text.EndsWith(title, StringComparison.Ordinal)).ToList();
                Require(hints.Count == 1, $"the empty list shows {hints.Count} hints (group open: {open})");
                Require(titles.Count == 1 && titles[0].text == (open ? "− " : "+ ") + title && titles[0].rect.yMin >= hints[0].rect.yMax,
                    $"the group does not stand under the hint (group open: {open})");
                Require(hints[0].rect.height >= Text.CalcHeight(hint, hints[0].rect.width), $"the hint is cut off (group open: {open})");
                Require(drawn.Any(e => e.kind == "label" && e.text != null && e.text.StartsWith(HeirLine(heir), StringComparison.Ordinal)) == open,
                    $"the heir's line and the fold disagree (group open: {open})");
            }
        }

        private static void CheckHeirLine(LivingWorldComponent comp, FactionState state, Figure heir, Figure stranger)
        {
            Page_People.RulerRow row = new Page_People().RulerRows(comp).Single(r => r.State == state);
            Require(row.Heir == heir && row.Person == state.faction.leader, "the row lost its ruler or the heir of the house");
            foreach (float width in new[] { 640f, 800f, 962f, 1280f })
            {
                float contentWidth = width - 16f;
                var bounds = new Rect(0f, 0f, contentWidth, Page_People.RulerRowHeight(contentWidth, heir: true) - 4f);
                var (person, home) = Page_People.RulerHitRects(bounds, contentWidth, heir: true);
                var (line, pin) = Page_People.HeirHitRects(bounds, contentWidth);
                var all = new[] { person, home, line, pin };
                Require(all.All(rect => rect.width >= 22f && rect.height >= 22f && rect.xMin >= bounds.xMin && rect.xMax <= bounds.xMax
                    && rect.yMin >= bounds.yMin && rect.yMax <= bounds.yMax), $"a part of the row leaves it at {width} pixels");
                for (int i = 0; i < all.Length; i++)
                    for (int j = i + 1; j < all.Length; j++)
                        Require(!all[i].Overlaps(all[j]), $"parts {i} and {j} of the row overlap at {width} pixels");
            }
        }

        private static void StaleActions(LivingWorldComponent comp, Pawn pawn, Lord lord, Figure figure, IncidentContext context, Settlement town)
        {
            Faction owner = town.Faction;
            Settlement other = comp.activeSettlements.Select(life => life.Settlement)
                .First(t => t != town && t.Faction == owner && t.Tile.Layer == town.Tile.Layer);
            Faction rival = comp.activeSettlements.Select(life => life.Settlement.Faction).First(f => f != owner && !f.IsPlayer);
            var host = AccessTools.Field(typeof(Pawn_GuestTracker), "hostFactionInt");
            var guest = pawn.guest;
            var oldHost = guest.HostFaction;
            var oldStatus = guest.guestStatusInt;
            BodyPartRecord tongue = pawn.health.hediffSet.GetNotMissingParts().First(p => p.def.defName == "Tongue");
            Hediff injury = HediffMaker.MakeHediff(HediffDefOf.MissingBodyPart, pawn, tongue);
            var replacement = context.CloneForLord(lord.loadID);
            void Stale(string name, Action change, Action restore, bool visible = false)
            {
                var command = Command(pawn);
                WithCard(command, card =>
                {
                    try
                    {
                        change();
                        Require(pawn.GetGizmos().OfType<KnownVoices.VisitorCommand>().Any() == visible, "wrong command visibility");
                        AssertInert(() => { command.action(); card.buttonBAction(); });
                    }
                    catch (InvalidOperationException e) { throw new InvalidOperationException($"{name}: {e.Message}", e); }
                    finally { restore(); }
                });
            }
            Stale("speech lost", () =>
            {
                pawn.health.AddHediff(injury);
                Require(pawn.Awake() && !pawn.Downed && pawn.GetPosture() == PawnPosture.Standing
                    && !pawn.health.capacities.CapableOf(PawnCapacityDefOf.Talking), "speech fixture must leave visitor awake and standing");
            }, () => pawn.health.RemoveHediff(injury));
            Stale("captive", () => { host.SetValue(guest, Faction.OfPlayer); guest.guestStatusInt = GuestStatus.Prisoner; Require(pawn.IsPrisonerOfColony && pawn.GetLord() == lord, "captivity fixture"); },
                () => { guest.guestStatusInt = oldStatus; host.SetValue(guest, oldHost); });
            Stale("recruited", () => pawn.SetFactionDirect(Faction.OfPlayer), () => pawn.SetFactionDirect(owner));
            Stale("changed owner", () => { town.SetFaction(rival); Require(town.Faction == rival && town.GetComponent<CompSettlementLife>().Active, "captured town must stay active"); },
                () => town.SetFaction(owner));
            Stale("different same-faction town", () => { Require(other.GetComponent<CompSettlementLife>().Active, "other town must stay active"); context.originId = other.ID; },
                () => context.originId = town.ID);
            Stale("return visit", () => figure.visits = 2, () => figure.visits = 1);
            Stale("figures off", () => LivingWorldMod.Stored.figures = false, () => LivingWorldMod.Stored.figures = true);
            Stale("unbound group", () => context.lordId = -1, () => context.lordId = lord.loadID);
            Stale("replacement context", () => comp.contexts.Add(replacement), () => comp.contexts.Remove(replacement), visible: true);
            Stale("lost membership", () => lord.ownedPawns.Remove(pawn), () => lord.ownedPawns.Add(pawn));
            Stale("deselected", Find.Selector.ClearSelection, () => Select(pawn));
            IntVec3 position = pawn.Position;
            Rot4 rotation = pawn.Rotation;
            Map map = pawn.Map;
            Stale("departed", () => pawn.DeSpawn(), () =>
            {
                GenSpawn.Spawn(pawn, position, map, rotation);
                if (!lord.ownedPawns.Contains(pawn)) lord.AddPawn(pawn);
            });
        }

        private static void VerifyHospitalityGuest(Map map, Pawn merchant)
        {
            IncidentDef def = IncidentDefOf.VisitorGroup;
            Type worker = HospitalityCompat.VisitorWorkerType;
            Require(def.Worker.GetType() == worker, "needs Hospitality's real visitor worker");
            Pawn guest = Arrive(map, def, ContextKind.Visit, out var context);
            bool figuresEnabled = LivingWorldMod.Stored.figures;
            try
            {
                Select(guest);
                Require(guest.GetLord().LordJob.GetType().Assembly == worker.Assembly && Figures.Of(guest) == null
                    && guest.GetInspectTabs().Any(t => t.GetType().Assembly == worker.Assembly && t.IsVisible),
                    "needs an ordinary unbound Hospitality guest with a visible native guest tab");
                LivingWorldMod.Stored.figures = false;
                var native = guest.GetGizmos().Select(GizmoIdentity).ToArray();
                LivingWorldMod.Stored.figures = figuresEnabled;
                var shown = guest.GetGizmos().ToArray();
                Require(!shown.Any(g => g is KnownVoices.VisitorCommand or VisitorIntroductions.IntroductionCommand),
                    "unbound Hospitality guest received a visitor command");
                Require(shown.Select(GizmoIdentity).SequenceEqual(native), "guest's original gizmos or actions changed");
                Log.Message($"[LivingWorld:test] known voices Hospitality pawn={guest.thingIDNumber} group={context.lordId} controls={shown.Length}");
            }
            finally
            {
                LivingWorldMod.Stored.figures = figuresEnabled;
                Select(merchant);
            }
        }

        private static (Type, string, string) GizmoIdentity(Gizmo gizmo) =>
            (gizmo.GetType(), (gizmo as Command)?.Label, (gizmo as Command_Action)?.action?.Method.Name);

        private static void Select(Pawn pawn)
        {
            Find.Selector.ClearSelection();
            Find.Selector.Select(pawn, playSound: false);
        }

        private static KnownVoices.VisitorCommand Command(Pawn pawn) => pawn.GetGizmos().OfType<KnownVoices.VisitorCommand>().Single();

        private static void WithCard(KnownVoices.VisitorCommand command, Action<Dialog_MessageBox> check)
        {
            var stack = Find.WindowStack;
            var windows = stack.Windows.ToArray();
            var world = Find.WorldSelector.SelectedObjects.ToArray();
            var mode = Find.World.renderer.wantedMode;
            object[] selected = Find.Selector.SelectedObjectsListForReading.ToArray();
            try
            {
                command.action();
                var added = stack.Windows.Except(windows).ToArray();
                Require(added.Length == 1 && added[0] is Dialog_MessageBox, "expected one stock report card");
                check((Dialog_MessageBox)added[0]);
            }
            finally
            {
                foreach (Window window in stack.Windows.Except(windows).ToArray()) stack.TryRemove(window, doCloseSound: false);
                Find.WorldSelector.ClearSelection();
                foreach (WorldObject obj in world) Find.WorldSelector.Select(obj);
                Find.World.renderer.wantedMode = mode;
                Find.Selector.ClearSelection();
                foreach (object obj in selected) Find.Selector.Select(obj, playSound: false);
            }
        }

        private static void AssertInert(Action action)
        {
            var windows = Find.WindowStack.Windows.ToArray();
            var world = Find.WorldSelector.SelectedObjects.ToArray();
            var mode = Find.World.renderer.wantedMode;
            action();
            Require(Find.WindowStack.Windows.SequenceEqual(windows) && Find.WorldSelector.SelectedObjects.SequenceEqual(world)
                && Find.World.renderer.wantedMode == mode, "retained callback changed windows or world selection");
        }

        private static void Require(bool condition, string message)
        {
            if (!condition) throw new InvalidOperationException(message);
        }

        private static void VerifyEmpireGizmo(Pawn pawn)
        {
            Type utility = AccessTools.TypeByName("VFEEmpire.HonorUtility");
            Type honorType = AccessTools.TypeByName("VFEEmpire.Honor");
            Type honorDefType = AccessTools.TypeByName("VFEEmpire.HonorDef");
            PreceptDef bestow = DefDatabase<PreceptDef>.GetNamedSilentFail("VFEE_BestowHonor");
            Require(ModsConfig.RoyaltyActive && pawn.Ideo != null && utility != null && honorType != null
                && honorDefType != null && bestow?.ritualPatternBase != null, "needs Empire's Royalty and honor ritual types");
            var postfix = Harmony.GetPatchInfo(AccessTools.Method(typeof(Pawn), nameof(Pawn.GetGizmos)))?.Postfixes;
            Require(postfix?.Any(p => p.PatchMethod.DeclaringType?.FullName == "VFEEmpire.HarmonyPatches.Patch_HonorsMisc") == true,
                "Empire's Pawn.GetGizmos postfix is not installed");
            Def honorDef = GenDefDatabase.GetDef(honorDefType, "VFEE_TheGreat", errorOnFail: false);
            Require(honorDef != null, "Empire honor fixture def missing");
            object honor = Activator.CreateInstance(honorType);
            AccessTools.Field(honorType, "def").SetValue(honor, honorDef);
            object tracker = AccessTools.Method(utility, "Honors").Invoke(null, new object[] { pawn });
            Ideo ideo = pawn.Ideo;
            Precept added = null;
            try
            {
                if (!ideo.PreceptsListForReading.Any(precept => precept.def == bestow))
                {
                    added = PreceptMaker.MakePrecept(bestow);
                    ideo.AddPrecept(added, init: true, fillWith: bestow.ritualPatternBase);
                }
                AccessTools.Method(tracker.GetType(), "AddHonor").Invoke(tracker, new[] { honor });
                string label = "VFEE.Honor.Bestow".Translate().Resolve();
                var native = (IEnumerable<Gizmo>)AccessTools.Method(tracker.GetType(), "GetGizmos").Invoke(tracker, null);
                Require(native.OfType<Command_Action>().Count(c => c.defaultLabel == label && c.action != null) == 1,
                    "fixture did not produce one native Bestow Honor action");
                Gizmo[] composed = pawn.GetGizmos().ToArray();
                Require(composed.OfType<Command_Action>().Count(c => c.defaultLabel == label && c.action != null) == 1
                    && composed.OfType<KnownVoices.VisitorCommand>().Count() == 1, "expected both Empire and visitor actions once");
            }
            finally
            {
                AccessTools.Method(utility, "RemoveAllHonors").Invoke(null, new object[] { pawn });
                if (added != null) ideo.RemovePrecept(added, replacing: true);
            }
        }
    }
}
