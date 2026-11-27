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
            int expectedCases = 10 + (empire ? 1 : 0);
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
                Case("stored story and quiet fallback", () =>
                {
                    byte story = context.story;
                    try
                    {
                        foreach (HomeStory sample in new[] { HomeStory.Fair, HomeStory.None, (HomeStory)byte.MaxValue })
                        {
                            context.story = (byte)sample;
                            string home = "LW_KnownVoices_Home".Translate(figure.name, town.Label).Resolve();
                            var command = Command(pawn);
                            string label = sample == HomeStory.Fair ? "LW_KnownVoices_AskReport" : "LW_KnownVoices_AskHome";
                            Require(command.defaultLabel == label.Translate().Resolve(), "wrong command label");
                            WithCard(command, card => Require(sample == HomeStory.Fair
                                ? card.text.Resolve().Contains("LW_KnownVoices_StoryFair".Translate().Resolve())
                                : card.text.Resolve() == home, "wrong stored report text"));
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
            Pawn threat = PawnGenerator.GeneratePawn(PawnKindDefOf.Colonist, enemy);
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
