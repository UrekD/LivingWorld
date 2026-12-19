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
    /// <summary>
    /// v0.4 Part G lane C (specs/followups.md §G3): the rendered tour of the landed followup summaries — the Region page's
    /// quiet recoveries and robbery lines (v0.4 4.4 A2/D), the settlement life tab's quiet recovery and dated road rows
    /// (v0.4 4.4 A2, 4.5 F) and the visitor's return mention in the inspect pane (v0.4 4.7 E1). Each step stages its own
    /// fixtures on production data, holds them through the capture with <see cref="HoldTraceFixture"/> and puts back exactly
    /// what it made. Completion runs through the scoped observers below: the owned draw sites report every painted followup
    /// row while <see cref="WatchingFollowups"/> is watching, and the step becomes ready only after two stable repaints with
    /// the exact expected string fully inside the viewport (Astra 05: target and scroll to exact visible rows after readiness).
    /// </summary>
    public static partial class UiTour
    {
        // ---- the followup row the current step observes (kind + town id + the exact resolved string) ----
        private static string followupKind;
        private static int followupId;
        private static string followupText;
        private static int followupStable;      // consecutive repaints with the exact row fully inside the viewport
        private static bool followupScrolled;   // the last reported repaint had to scroll the row into view first

        internal static bool IsFollowupsStep => IsTraceStep && steps[step].name != null
            && steps[step].name.StartsWith("followups-", StringComparison.Ordinal);

        /// <summary>True while the owned draw site of <paramref name="panel"/> should report its followup rows to the tour.</summary>
        internal static bool WatchingFollowups(object panel) =>
            waitingForRepaint && IsFollowupsStep && nextFrame == null && expectedTracePanel != null
            && ReferenceEquals(panel, expectedTracePanel) && Event.current?.type == EventType.Repaint;

        /// <summary>
        /// One painted followup row at an owned draw site: tracks the target by panel, row kind and id, scrolls it into view
        /// after layout and becomes ready after two stable repaints with the exact expected string fully inside the viewport.
        /// Synthetic input never reaches here (the repaint gate is the same as for the other trace steps).
        /// </summary>
        internal static void ObserveFollowup(object panel, string kind, int id, string text, Rect row, Rect viewport, ref Vector2 scroll)
        {
            if (!WatchingFollowups(panel) || kind != followupKind || id != followupId) return;
            bool outside = row.yMin < scroll.y || row.yMax > scroll.y + viewport.height;
            if (text != followupText)
            {
                followupStable = 0;
                return;
            }
            if (outside)
            {
                scroll.y = row.yMin < scroll.y ? row.yMin : row.yMax - viewport.height; // the smallest move that shows the whole row
                followupScrolled = true;
                followupStable = 0;
                return;
            }
            if (followupScrolled)
            {
                followupScrolled = false; // the repaint right after the scroll settles; it does not count
                followupStable = 0;
                return;
            }
            if (++followupStable >= 2) MarkReady();
        }

        /// <summary>Declares the row the running step observes; every followups step calls this before its panel draws.</summary>
        private static void ExpectFollowup(string kind, int id, string text)
        {
            followupKind = kind;
            followupId = id;
            followupText = text;
            followupStable = 0;
            followupScrolled = false;
        }

        static partial void AddFollowupsTour()
        {
            AddTraceStep("followups-recovered-region", FollowupsRecoveredRegionStep);
            AddTraceStep("followups-robberies", FollowupsRobberiesStep);
            AddTraceStep("followups-recovered", FollowupsRecoveredStep);
            AddTraceStep("followups-road", FollowupsRoadStep);
            AddTraceStep("followups-visitor", FollowupsVisitorStep);
            // v0.4 item 28: the paused colony and globe siege clicks and the followups row cost.
            AddTraceStep("followups-siege-click-colony", FollowupsSiegeClickColonyStep);
            AddTraceStep("followups-siege-click-globe", FollowupsSiegeClickGlobeStep);
            AddTraceStep("followups-cost", FollowupsCostStep);
        }

        private static Vector2 TownLatLon(Settlement town) =>
            Territory.LayerOf(town.Tile) != null ? Find.WorldGrid.LongLatOf(town.Tile) : Vector2.zero;

        private static string RecoveredText(int tick, Settlement town) =>
            "LW_Followup_Recovered".Translate(GenDate.DateFullStringAt(tick, TownLatLon(town)).Named("DATE"), town.Label.Named("TOWN")).Resolve();

        /// <summary>Follows the town if it is not followed yet; the cleanup unfollows it again only when this step followed it.</summary>
        private static bool FollowTownIfAbsent(Settlement town)
        {
            if (Follows.Is(FollowKind.Town, town.ID)) return false;
            Follows.Toggle(FollowKind.Town, town.ID, town.Label);
            return true;
        }

        private static FollowKey FollowKeyOf(LivingWorldComponent comp, int townId)
        {
            foreach (FollowKey f in comp.followed)
                if (f.kind == FollowKind.Town && f.id == townId) return f;
            return null;
        }

        /// <summary>
        /// v0.4 X (user decision 2026-12-18): the three followup displays ship OFF by default and gate their own reads;
        /// a tour step that reads or paints their lines turns them on for the step and returns the restore for the step's
        /// own fixture cleanup. Display only — no recording depends on these.
        /// </summary>
        private static System.Action HoldFollowupDisplays()
        {
            bool robbery = LivingWorldMod.Stored.showRobberyReports;
            bool road = LivingWorldMod.Stored.showRoadHistory;
            bool visitor = LivingWorldMod.Stored.showVisitorRecalls;
            LivingWorldMod.Stored.showRobberyReports = true;
            LivingWorldMod.Stored.showRoadHistory = true;
            LivingWorldMod.Stored.showVisitorRecalls = true;
            return () =>
            {
                LivingWorldMod.Stored.showRobberyReports = robbery;
                LivingWorldMod.Stored.showRoadHistory = road;
                LivingWorldMod.Stored.showVisitorRecalls = visitor;
            };
        }

        /// <summary>Opens the Chronicle's Region page and returns it, the way the landing anniversary step does.</summary>
        private static Page_Region OpenRegionPage()
        {
            Find.MainTabsRoot.SetCurrentTab(DefDatabase<MainButtonDef>.GetNamed("LW_Chronicle"), playSound: false);
            var window = Find.WindowStack.WindowOfType<MainTabWindow_Chronicle>() ?? throw new InvalidOperationException("Chronicle did not open");
            window.SelectPage(1);
            return (Page_Region)Traverse.Create(window).Field("pages").GetValue<List<ChroniclePage>>()[1];
        }

        /// <summary>
        /// followups-recovered-region: a followed town's quiet recovery and its robbery line together under the town's row on
        /// the Region page (A2/D "both summaries together"; the quiet hint is suppressed while either summary exists).
        /// </summary>
        private static void FollowupsRecoveredRegionStep()
        {
            var comp = TraceContext.Live ?? throw new InvalidOperationException("The followups region tour requires a live Chronicle");
            var life = AgencyChecks.TradeMemoryFixture.FindTown() ?? throw new InvalidOperationException("No active town for the followups region tour");
            var town = life.Settlement;
            var ticks = Find.TickManager;
            TimeSpeed speed = ticks.CurTimeSpeed;
            int today = SimClock.TicksAbs / GenDate.TicksPerDay;
            var savedTicks = new List<int>(life.recoveryTicks);
            FollowKey key = FollowKeyOf(comp, town.ID);
            var releaseFollowups = HoldFollowupDisplays(); // v0.4 X: the robbery line below reads through the display gate
            var savedRobberyDays = key == null ? null : new List<int>(key.robberyDays);
            var savedRobberyCounts = key == null ? null : new List<int>(key.robberyCounts);
            bool followedHere = false;
            // v0.4 N33: the cleanup is registered before the first staging throw, so a failure mid-stage also unwinds
            // the display hold and whatever the stage managed to touch (as the visitor step does).
            HoldTraceFixture(() =>
            {
                releaseFollowups();
                life.recoveryTicks.Clear();
                life.recoveryTicks.AddRange(savedTicks);
                if (key != null)
                {
                    if (savedRobberyDays != null)
                    {
                        key.robberyDays.Clear();
                        key.robberyDays.AddRange(savedRobberyDays);
                        key.robberyCounts.Clear();
                        key.robberyCounts.AddRange(savedRobberyCounts);
                        key.robberyVersion++;
                    }
                    else if (followedHere)
                    {
                        key.robberyDays.Clear();
                        key.robberyCounts.Clear();
                    }
                }
                if (followedHere) Follows.Toggle(FollowKind.Town, town.ID, town.Label);
                Find.MainTabsRoot.EscapeCurrentTab(playSound: false);
                if (ticks.CurTimeSpeed != speed) ticks.CurTimeSpeed = speed;
            });
            followedHere = FollowTownIfAbsent(town);
            key = FollowKeyOf(comp, town.ID) ?? throw new InvalidOperationException("The follow list is full; the followups region tour needs a free slot");
            key.robberyDays.Add(today);
            key.robberyCounts.Add(2);
            key.robberyVersion++;
            life.recoveryTicks.Clear();
            for (int i = 3; i >= 0; i--) life.recoveryTicks.Add((today - i) * GenDate.TicksPerDay + GenDate.TicksPerDay / 2);
            string expected = RecoveredText(life.recoveryTicks[life.recoveryTicks.Count - 1], town);
            string robbery = Follows.RobberyLine(key, SimClock.TicksAbs);
            if (robbery.NullOrEmpty()) throw new InvalidOperationException("The staged robbery memory produced no line");
            if (speed != TimeSpeed.Paused) ticks.CurTimeSpeed = TimeSpeed.Paused;
            if (ticks.CurTimeSpeed != TimeSpeed.Paused) throw new InvalidOperationException("Could not pause for the followups region tour");
            CloseDialogs();
            var page = OpenRegionPage();
            ExpectTraceRepaint(page, rows => false); // the anniversary reports never complete this step; the observers do
            ExpectFollowup("recovery", town.ID, expected);
            Log.Message($"[LivingWorld:ui] followups recovered-region: town {town.ID} '{town.Label}', recovery '{expected}', robbery '{robbery}'");
        }

        /// <summary>followups-robberies: the robbery line of a followed town on the Region page, alone (no recovery staged).</summary>
        private static void FollowupsRobberiesStep()
        {
            var comp = TraceContext.Live ?? throw new InvalidOperationException("The followups robbery tour requires a live Chronicle");
            var life = AgencyChecks.TradeMemoryFixture.FindTown() ?? throw new InvalidOperationException("No active town for the followups robbery tour");
            var town = life.Settlement;
            var ticks = Find.TickManager;
            TimeSpeed speed = ticks.CurTimeSpeed;
            int today = SimClock.TicksAbs / GenDate.TicksPerDay;
            FollowKey key = FollowKeyOf(comp, town.ID);
            var releaseFollowups = HoldFollowupDisplays(); // v0.4 X: the robbery line below reads through the display gate
            var savedRobberyDays = key == null ? null : new List<int>(key.robberyDays);
            var savedRobberyCounts = key == null ? null : new List<int>(key.robberyCounts);
            bool followedHere = false;
            // v0.4 N33: the cleanup is registered before the first staging throw, so a failure mid-stage also unwinds
            // the display hold and whatever the stage managed to touch (as the visitor step does).
            HoldTraceFixture(() =>
            {
                releaseFollowups();
                if (key != null)
                {
                    if (savedRobberyDays != null)
                    {
                        key.robberyDays.Clear();
                        key.robberyDays.AddRange(savedRobberyDays);
                        key.robberyCounts.Clear();
                        key.robberyCounts.AddRange(savedRobberyCounts);
                        key.robberyVersion++;
                    }
                    else if (followedHere)
                    {
                        key.robberyDays.Clear();
                        key.robberyCounts.Clear();
                    }
                }
                if (followedHere) Follows.Toggle(FollowKind.Town, town.ID, town.Label);
                Find.MainTabsRoot.EscapeCurrentTab(playSound: false);
                if (ticks.CurTimeSpeed != speed) ticks.CurTimeSpeed = speed;
            });
            followedHere = FollowTownIfAbsent(town);
            key = FollowKeyOf(comp, town.ID) ?? throw new InvalidOperationException("The follow list is full; the followups robbery tour needs a free slot");
            key.robberyDays.Add(today);
            key.robberyCounts.Add(1);
            key.robberyVersion++;
            string expected = Follows.RobberyLine(key, SimClock.TicksAbs);
            if (expected.NullOrEmpty()) throw new InvalidOperationException("The staged robbery memory produced no line");
            if (speed != TimeSpeed.Paused) ticks.CurTimeSpeed = TimeSpeed.Paused;
            if (ticks.CurTimeSpeed != TimeSpeed.Paused) throw new InvalidOperationException("Could not pause for the followups robbery tour");
            CloseDialogs();
            var page = OpenRegionPage();
            ExpectTraceRepaint(page, rows => false);
            ExpectFollowup("robbery", town.ID, expected);
            Log.Message($"[LivingWorld:ui] followups robberies: town {town.ID} '{town.Label}', line '{expected}'");
        }

        /// <summary>
        /// Opens the settlement life tab of <paramref name="town"/> the way the town memory step does, pausing the game,
        /// and leaves the selection and the pane for the caller's fixture.
        /// </summary>
        private static void OpenSettlementTab(Settlement town, TimeSpeed speed, System.Action extraCleanup)
        {
            var ticks = Find.TickManager;
            HoldTraceFixture(() =>
            {
                Find.World.UI.inspectPane.OpenTabType = null;
                Find.WorldSelector.ClearSelection();
                extraCleanup?.Invoke();
                if (ticks.CurTimeSpeed != speed) ticks.CurTimeSpeed = speed;
            });
            if (speed != TimeSpeed.Paused) ticks.CurTimeSpeed = TimeSpeed.Paused;
            if (ticks.CurTimeSpeed != TimeSpeed.Paused) throw new InvalidOperationException("Could not pause for the followups tab tour");
            CloseDialogs();
            Find.MainTabsRoot.EscapeCurrentTab(playSound: false);
            CameraJumper.TryJumpAndSelect(town);
            TownMarketAdviceChecks.Tab.TradeTourScroll = Vector2.zero;
            nextFrame = () => Find.World.UI.inspectPane.OpenTabType = typeof(WITab_SettlementLife);
        }

        private static List<RoadDay> SnapshotRoadHistory(RoadState st)
        {
            var snapshot = new List<RoadDay>(st.history.Count);
            foreach (RoadDay r in st.history)
                snapshot.Add(r == null ? null : new RoadDay { pair = r.pair, day = r.day, units = r.units, arrivals = r.arrivals });
            return snapshot;
        }

        /// <summary>followups-recovered: the town's quiet recovery among its recent history rows in the settlement life tab.</summary>
        private static void FollowupsRecoveredStep()
        {
            var life = AgencyChecks.TradeMemoryFixture.FindTown() ?? throw new InvalidOperationException("No active town for the followups recovered tour");
            var town = life.Settlement;
            var ticks = Find.TickManager;
            TimeSpeed speed = ticks.CurTimeSpeed;
            int today = SimClock.TicksAbs / GenDate.TicksPerDay;
            var savedTicks = new List<int>(life.recoveryTicks);
            life.recoveryTicks.Clear();
            life.recoveryTicks.Add(today * GenDate.TicksPerDay + GenDate.TicksPerDay / 2);
            string expected = RecoveredText(life.recoveryTicks[0], town);
            OpenSettlementTab(town, speed, () =>
            {
                life.recoveryTicks.Clear();
                life.recoveryTicks.AddRange(savedTicks);
            });
            var tab = TownMarketAdviceChecks.Tab;
            ExpectTraceRepaint(tab, rows => Find.WorldSelector.SingleSelectedObject == town);
            ExpectFollowup("recovery", town.ID, expected);
            Log.Message($"[LivingWorld:ui] followups recovered: town {town.ID} '{town.Label}', row '{expected}'");
        }

        /// <summary>followups-road: the newest dated road row of the town in the settlement life tab (4.5 F), staged on the pair to another active town.</summary>
        private static void FollowupsRoadStep()
        {
            var comp = TraceContext.Live ?? throw new InvalidOperationException("The followups road tour requires a live Chronicle");
            RoadState st = Roads.State ?? throw new InvalidOperationException("No road state for the followups road tour");
            var life = AgencyChecks.TradeMemoryFixture.FindTown() ?? throw new InvalidOperationException("No active town for the followups road tour");
            var town = life.Settlement;
            var other = comp.activeSettlements.FirstOrDefault(s => s != null && s.Active && s.Settlement != null && s.Settlement.ID != town.ID)?.Settlement
                ?? throw new InvalidOperationException("No second active town for the followups road tour");
            var ticks = Find.TickManager;
            TimeSpeed speed = ticks.CurTimeSpeed;
            var releaseFollowups = HoldFollowupDisplays(); // v0.4 X: the road row below reads through the display gate
            var snapshot = SnapshotRoadHistory(st);
            // v0.4 N33: the tab opens (and with it the fixture) before the first staging throw, so a failure mid-stage
            // also unwinds the display hold and the staged road row.
            OpenSettlementTab(town, speed, () =>
            {
                releaseFollowups();
                st.history.Clear();
                foreach (RoadDay r in snapshot) st.history.Add(r);
                st.RebuildHistoryIndex();
                st.historyVersion++;
            });
            long pair = Roads.PairKey(town.ID, other.ID);
            RoadHistory.Note(st, pair, SimClock.TicksAbs, 12.0, 1);
            string expected = RoadHistory.Lines(st, town, SimClock.TicksAbs).FirstOrDefault();
            if (expected.NullOrEmpty()) throw new InvalidOperationException("The staged road row produced no line");
            var tab = TownMarketAdviceChecks.Tab;
            ExpectTraceRepaint(tab, rows => Find.WorldSelector.SingleSelectedObject == town);
            ExpectFollowup("road", town.ID, expected);
            Log.Message($"[LivingWorld:ui] followups road: town {town.ID} '{town.Label}' with {other.Label}, row '{expected}'");
        }

        /// <summary>
        /// followups-visitor: the visitor's return mention (v0.4 4.7 E1) in the inspect pane. v0.4 N8/N22/N23: the step
        /// returns to the colony first (the preceding road step leaves the tour on the planet view), stages its own
        /// registered visit through the production API with the cleanup installed BEFORE spawning, tracks the pawn that
        /// actually joined the lord (a visit can register a traveller or swap in an existing one), fails loudly when the
        /// registration is missing (unverified ≠ passed) and gates readiness on the staged visitor being the only
        /// selection whose inspect text — the exact string the vanilla pane renders — carries the mention.
        /// </summary>
        private static void FollowupsVisitorStep()
        {
            var comp = TraceContext.Live ?? throw new InvalidOperationException("The followups visitor tour requires a live Chronicle");
            // v0.4 N22: return to the colony — staging a colony visit from the planet view would certify the wrong view.
            if (Current.Game.CurrentMap != Neighbourhood.Home) Current.Game.CurrentMap = Neighbourhood.Home;
            Map map = Find.CurrentMap;
            if (map == null || !map.IsPlayerHome)
            {
                Log.Message("[LivingWorld:ui] followups visitor: no colony map, step skipped");
                ReadyWithoutRowRepaint();
                return;
            }
            // v0.4 N8: the mention needs an armed war-dead memory; without it the fixture can never produce its output.
            if (!WarDead.Active)
            {
                Log.Message("[LivingWorld:ui] followups visitor: war-dead memories are off, the mention cannot arm, step skipped");
                ReadyWithoutRowRepaint();
                return;
            }
            var life = AgencyChecks.TradeMemoryFixture.FindTown();
            if (life == null || !FactionState.IsSimulated(life.Settlement.Faction) || life.Settlement.Faction.defeated)
            {
                Log.Message("[LivingWorld:ui] followups visitor: no simulated non-defeated town to stage a visit from, step skipped");
                ReadyWithoutRowRepaint();
                return;
            }
            Settlement town = life.Settlement;
            Faction faction = town.Faction;
            var releaseFollowups = HoldFollowupDisplays(); // v0.4 X: the mention below reads through the display gate
            // v0.4 N23: the cleanup is installed BEFORE spawning so an exception mid-stage also unwinds; the holders
            // let it act on whatever the stage managed to create, including the pawn that actually joined the lord.
            Pawn staged = null, joined = null;
            Lord lord = null;
            WorldParty party = null;
            ChronicleEntry credit = null;
            var selected = Find.Selector.SelectedObjectsListForReading.ToArray();
            var speed = Find.TickManager.CurTimeSpeed;
            HoldTraceFixture(() =>
            {
                releaseFollowups(); // v0.4 X
                if (credit != null) comp.chronicle.entries.Remove(credit);
                DiscardStagedVisitor(comp, map, lord, joined ?? staged);
                party?.Destroy(); // v0.4 N30: the launched visit party is bookkeeping only; destroy it in cleanup so no party arrives under the fixture's claim and a mid-stage throw unwinds it too
                Find.Selector.ClearSelection();
                foreach (object obj in selected) Find.Selector.Select(obj, playSound: false);
                Find.MainTabsRoot.EscapeCurrentTab(playSound: false);
                if (Find.TickManager.CurTimeSpeed != speed) Find.TickManager.CurTimeSpeed = speed;
            });
            if (speed != TimeSpeed.Paused) Find.TickManager.CurTimeSpeed = TimeSpeed.Paused;
            if (Find.TickManager.CurTimeSpeed != TimeSpeed.Paused) throw new InvalidOperationException("Could not pause for the followups visitor tour");
            CloseDialogs();
            // v0.4 N8: stage the registered visit through the production API: a launched visitor party for the claim, a
            // fresh pawn under the Bridge's visit scope and a LordJob_VisitColony lord, exactly as E01 arms its visitor.
            staged = PawnGenerator.GeneratePawn(new PawnGenerationRequest(faction.RandomPawnKind(), faction,
                PawnGenerationContext.NonPlayer, forceGenerateNewPawn: true, canGeneratePawnRelations: false));
            IntVec3 cell = CellFinder.TryFindRandomCellNear(map.Center, map, 12, c => c.Standable(map), out IntVec3 found) ? found : map.Center;
            GenSpawn.Spawn(staged, cell, map);
            party = WorldParty.Launch(LWPartyDefOf.LW_Visitors, faction, town, map.Parent);
            // v0.4 N30: ONE lord, made with the figures system off. A linked visit under figures-on can swap a
            // pre-existing traveller figure into the lord (Figures.TravellerArrived -> Swap), and the cleanup would
            // then discard a world figure that was already there; with figures off the stage only ever meets its own
            // fresh pawn. The party is destroyed in the cleanup above (bookkeeping only: no party arrives under the
            // fixture's claim), so a mid-stage throw unwinds it too.
            bool ewasFigures = LivingWorldMod.Stored.figures;
            try
            {
                Bridge.Scope = new IncidentContext
                {
                    kind = ContextKind.Visit, originId = town.ID, originName = town.Label, factionId = faction.loadID,
                    partyId = party.ID, createdTicks = Find.TickManager.TicksGame, mapLabel = map.Parent?.Label,
                };
                LivingWorldMod.Stored.figures = false;
                lord = LordMaker.MakeNewLord(faction, new LordJob_VisitColony(faction, cell), map, new List<Pawn> { staged });
            }
            finally
            {
                Bridge.Scope = null;
                LivingWorldMod.Stored.figures = ewasFigures;
            }
            // v0.4 N23/N30: with the figures system off the stage cannot swap, so the lord keeps the fresh pawn; the
            // lookup stays as a guard, and the cleanup drops exactly that pawn (never a pre-existing figure record).
            joined = lord?.ownedPawns.FirstOrDefault(p => p.Faction != null && p.Faction.loadID == faction.loadID) ?? staged;
            IncidentContext ctx = lord == null ? null : Bridge.ContextOf(lord);
            // v0.4 N8/N22: a visit the production path did not register is unverified — the step fails, never advances
            // as ready. The ctx.id >= 2 check keeps the credited account's order before the registration.
            if (ctx == null || ctx.kind != ContextKind.Visit || ctx.partyId < 0 || ctx.originId != town.ID || ctx.factionId != faction.loadID || ctx.id < 2)
                throw new InvalidOperationException($"followups-visitor: the staged visit lord got no usable context (unverified ≠ passed; lord {lord?.loadID.ToString() ?? "none"}, ctx id {ctx?.id.ToString() ?? "none"})");
            int nowAbs = SimClock.TicksAbs;
            int arrivalAbs = nowAbs - (Find.TickManager.TicksGame - ctx.createdTicks);
            credit = new ChronicleEntry
            {
                id = ctx.id - 1, // v0.4 N8: ctx.id >= 2 was checked above, so the account predates the registration by order
                def = LWChronicleDefOf.LW_WarDeadReturned,
                factionA = Faction.OfPlayer.loadID,
                factionB = ctx.factionId,
                worldObjectId = ctx.originId,
                ticksAbs = arrivalAbs - GenDate.TicksPerDay,
                text = "The colony returned a fallen traveller to their town.",
            };
            comp.chronicle.entries.Add(credit);
            string mention = VisitorStories.ReturnMention(comp, joined, nowAbs);
            string extra = mention.NullOrEmpty() ? null : PawnInspect.ExtraLines(joined);
            if (mention.NullOrEmpty() || extra == null || !extra.Contains(mention))
            {
                // v0.4 review 28 holds on the staged visit: the staged visit produced no mention — the step's own output
                // is missing, so the step fails instead of advancing the tour as a skip.
                throw new InvalidOperationException($"followups-visitor: the staged visit for {joined.Name.ToStringShort} produced no mention (unverified ≠ passed)");
            }
            // v0.4 N22: select ONLY the staged visitor and require the expected inspect text at the repaint gate.
            Find.Selector.ClearSelection();
            CameraJumper.TryJumpAndSelect(joined);
            Log.Message($"[LivingWorld:ui] followups visitor: {joined.Name.ToStringShort} of {ctx.originId} carries '{mention}'");
            nextFrame = () =>
            {
                // The vanilla inspect pane has no scoped observer row, so the gate re-reads the exact string the pane
                // renders (the GetInspectString patch appends PawnInspect.ExtraLines) and the single selection.
                var sole = Find.Selector.SelectedObjectsListForReading;
                if (sole.Count != 1 || !ReferenceEquals(sole.First(), joined))
                    throw new InvalidOperationException("followups-visitor: the staged visitor is not the only selected pawn at the repaint gate");
                string shown = joined.GetInspectString();
                if (shown.NullOrEmpty() || !shown.Contains(mention))
                    throw new InvalidOperationException($"followups-visitor: the inspect pane does not show the mention at the repaint gate: [{shown ?? "(null)"}]");
                MarkReady();
            };
        }

        // v0.4 N8/N23: put back exactly what the step staged — the visit lord, its context, the fresh pawn and any figure
        // record the registered visit added (E01's teardown shape, extended to the pawn that actually joined).
        private static void DiscardStagedVisitor(LivingWorldComponent comp, Map map, Lord lord, Pawn visitor)
        {
            if (lord != null)
            {
                if (map.lordManager.lords.Contains(lord)) map.lordManager.RemoveLord(lord);
                else map.lordManager.lords.Remove(lord);
                comp.contexts.RemoveAll(c => c.lordId == lord.loadID);
            }
            if (visitor != null && !visitor.Discarded)
            {
                // v0.4 N23: a registered visit can add a figure record pointing at the pawn — drop it too and reset the cache.
                comp.figures.RemoveAll(f => f.pawn == visitor);
                Figures.ResetCache();
                if (visitor.Spawned) visitor.DeSpawn();
                if (!Find.WorldPawns.Contains(visitor)) Find.WorldPawns.PassToWorld(visitor, PawnDiscardDecideMode.Discard);
            }
        }

        // ---- v0.4 item 28: the paused colony and globe siege clicks -----------------------------------------------

        private static MovementChecks.Fixture followupsSiegeFixture;
        private static WorldParty followupsSiegeBand;
        private static Matter followupsSiegeMatter;
        private static TributaryRecord followupsSiegeTributary;
        private static TimeSpeed followupsSiegeSpeed = TimeSpeed.Paused;

        /// <summary>
        /// followups-siege-click-colony: a live siege band staged on a colony-held tributary town (the M7 shape), then the
        /// exact click sequence the Region page's siege row performs — row recheck, jump and select, arm, highlight —
        /// from the paused colony view. The fixture is held through the globe step (<see cref="HoldTraceFixture"/>'s
        /// throughStep) and disposed there.
        /// </summary>
        private static void FollowupsSiegeClickColonyStep()
        {
            if (TraceContext.Live == null) throw new InvalidOperationException("The siege click tour requires a live Chronicle");
            if (Current.Game.CurrentMap != Neighbourhood.Home) Current.Game.CurrentMap = Neighbourhood.Home;
            Map map = Find.CurrentMap;
            if (map == null || !map.IsPlayerHome) throw new InvalidOperationException("The siege click tour requires the colony view");
            followupsSiegeFixture = new MovementChecks.Fixture();
            // v0.4 item 28: the attacker must be hostile to the besieged town's faction (M7's shape) — Sieges.Relevant
            // rejects a band that is only hostile to the player, and the row never appears.
            var enemy = Find.FactionManager.AllFactionsListForReading.FirstOrDefault(x =>
                !x.Hidden && !x.defeated && FactionState.IsSimulated(x) && x.HostileTo(followupsSiegeFixture.B.Faction));
            if (enemy == null) { followupsSiegeFixture.Dispose(); followupsSiegeFixture = null; throw new InvalidOperationException("No hostile simulated faction to stage a siege attacker"); }
            followupsSiegeSpeed = Find.TickManager.CurTimeSpeed;
            HoldTraceFixture(() =>
            {
                followupsSiegeFixture?.Dispose();
                followupsSiegeFixture = null;
                followupsSiegeBand = null;
                followupsSiegeMatter = null;
                if (followupsSiegeTributary != null) LivingWorldComponent.Instance.tributaries.Remove(followupsSiegeTributary);
                followupsSiegeTributary = null;
                Find.Selector.ClearSelection();
                Find.MainTabsRoot.EscapeCurrentTab(playSound: false);
                if (Find.TickManager.CurTimeSpeed != followupsSiegeSpeed) Find.TickManager.CurTimeSpeed = followupsSiegeSpeed;
            }, throughStep: "followups-siege-click-globe");
            if (followupsSiegeSpeed != TimeSpeed.Paused) Find.TickManager.CurTimeSpeed = TimeSpeed.Paused;
            if (Find.TickManager.CurTimeSpeed != TimeSpeed.Paused) throw new InvalidOperationException("Could not pause for the siege click tour");
            CloseDialogs();
            StageSiegeBand(enemy);
            ClickSiegeRow("colony");
        }

        /// <summary>followups-siege-click-globe: the same staged band and click sequence from the globe view. Run
        /// focused it stages its own fixture (and cleans it up itself); run after the colony step it reuses the held one.</summary>
        private static void FollowupsSiegeClickGlobeStep()
        {
            if (followupsSiegeFixture == null)
            {
                followupsSiegeFixture = new MovementChecks.Fixture();
                var enemy = Find.FactionManager.AllFactionsListForReading.FirstOrDefault(x =>
                    !x.Hidden && !x.defeated && FactionState.IsSimulated(x) && x.HostileTo(followupsSiegeFixture.B.Faction));
                if (enemy == null) { followupsSiegeFixture.Dispose(); followupsSiegeFixture = null; throw new InvalidOperationException("No hostile simulated faction to stage a siege attacker"); }
                followupsSiegeSpeed = Find.TickManager.CurTimeSpeed;
                HoldTraceFixture(() =>
                {
                    followupsSiegeFixture?.Dispose();
                    followupsSiegeFixture = null;
                    followupsSiegeBand = null;
                    followupsSiegeMatter = null;
                    if (followupsSiegeTributary != null) LivingWorldComponent.Instance.tributaries.Remove(followupsSiegeTributary);
                    followupsSiegeTributary = null;
                    Find.Selector.ClearSelection();
                    Find.MainTabsRoot.EscapeCurrentTab(playSound: false);
                    if (Find.TickManager.CurTimeSpeed != followupsSiegeSpeed) Find.TickManager.CurTimeSpeed = followupsSiegeSpeed;
                });
                if (followupsSiegeSpeed != TimeSpeed.Paused) Find.TickManager.CurTimeSpeed = TimeSpeed.Paused;
                if (Find.TickManager.CurTimeSpeed != TimeSpeed.Paused) throw new InvalidOperationException("Could not pause for the siege click tour");
                CloseDialogs();
                StageSiegeBand(enemy);
            }
            if (followupsSiegeBand == null) throw new InvalidOperationException("The globe siege click has no staged band");
            if (!WorldRendererUtility.WorldSelected)
            {
                CameraJumper.TryShowWorld();
                void Wait()
                {
                    if (!WorldRendererUtility.WorldSelected) { nextFrame = Wait; return; }
                    // v0.4 item 28: the player watching the colony's planet has its surface layer selected — the same
                    // layer the staged band lives on (VisibleOnLayer compares against Find.WorldSelector.SelectedLayer).
                    if (Find.WorldSelector.SelectedLayer != followupsSiegeBand.Tile.Layer)
                        Find.WorldSelector.SelectedLayer = followupsSiegeBand.Tile.Layer;
                    ClickSiegeRow("globe");
                }
                nextFrame = Wait;
                return;
            }
            if (Find.WorldSelector.SelectedLayer != followupsSiegeBand.Tile.Layer)
                Find.WorldSelector.SelectedLayer = followupsSiegeBand.Tile.Layer;
            ClickSiegeRow("globe");
        }

        /// <summary>Stages the live siege band on the fixture's colony-held town, exactly as M7 does headless.</summary>
        private static void StageSiegeBand(Faction enemy)
        {
            int tick = Find.TickManager.TicksGame;
            followupsSiegeBand = followupsSiegeFixture.Party(LWPartyDefOf.LW_WarBand, faction: enemy);
            followupsSiegeBand.siegeUntilTick = tick;
            followupsSiegeBand.siegeFactionId = followupsSiegeFixture.B.Faction.loadID; // a live AddSieges row at B (Besieging => PublicGoal)
            followupsSiegeTributary = new TributaryRecord { settlementId = followupsSiegeFixture.B.ID, state = TributaryState.Held, townName = followupsSiegeFixture.B.Label };
            LivingWorldComponent.Instance.tributaries.Add(followupsSiegeTributary);
            MovementChecks.Require(LivingWorld.OpenMatters.Build(tick).Any(m => m.kind == MatterKind.Siege && m.sortId == followupsSiegeBand.ID),
                "the staged siege produced no eligible Region row");
            // v0.4 item 28: capture the row now — the page's matters build can differ across a view switch, and the
            // click sequence rechecks the same captured row in both views.
            followupsSiegeMatter = LivingWorld.OpenMatters.Build(tick).First(m => m.kind == MatterKind.Siege && m.sortId == followupsSiegeBand.ID);
        }

        /// <summary>
        /// The Region page's siege-row click drives Page_Region's real row-click handler (ClickMatterTarget, v0.4 N31)
        /// on the captured row: recheck the live band, jump and select it, arm the emphasis and hand it to the draw
        /// layer's highlight. The camera jump tweens, so the centred check re-arms across frames until the
        /// RepaintTimeout gates it.
        /// </summary>
        private static void ClickSiegeRow(string view)
        {
            int tick = Find.TickManager.TicksGame;
            Matter matter = followupsSiegeMatter;
            MovementChecks.Require(matter != null, $"the staged siege has no Region row in the {view} view");
            new Page_Region().ClickMatterTarget(matter, tick);
            MovementChecks.Require(Find.WorldSelector.SingleSelectedObject == followupsSiegeBand, $"the {view} view did not select the band (the handler refused or misfired)");
            Log.Message($"[LivingWorld:ui] followups siege click ({view}): band {followupsSiegeBand.ID} rechecked, armed and highlighted through the real row-click handler");
            void Retry()
            {
                if (Centred(followupsSiegeBand))
                {
                    Log.Message($"[LivingWorld:ui] followups siege click ({view}): camera centred on the band");
                    MarkReady();
                    return;
                }
                // re-arm: the jump tweens; the tour's repaint timeout fails the step loudly if it never lands.
                nextFrame = Retry;
            }
            nextFrame = Retry;
        }

        /// <summary>followups-cost: the Region page's followup resolution cost — staged robbery and recovery summaries
        /// over several towns, timed Build + line resolution, then the page repaints the staged rows under the observer.</summary>
        private static void FollowupsCostStep()
        {
            var comp = TraceContext.Live ?? throw new InvalidOperationException("The followups cost tour requires a live Chronicle");
            if (Current.Game.CurrentMap != Neighbourhood.Home) Current.Game.CurrentMap = Neighbourhood.Home;
            Map map = Find.CurrentMap;
            if (map == null || !map.IsPlayerHome) throw new InvalidOperationException("The followups cost tour requires the colony view");
            var towns = comp.activeSettlements
                .Where(s => s != null && s.Active && s.Settlement != null && s.Settlement.Spawned)
                .Select(s => s.Settlement).Distinct().Take(6).ToList();
            if (towns.Count == 0) throw new InvalidOperationException("No active town to stage followup summaries on");
            var speed = Find.TickManager.CurTimeSpeed;
            var staged = new List<(FollowKey key, List<int> days, List<int> counts, CompSettlementLife life, List<int> recov, bool followedHere)>();
            var releaseFollowups = HoldFollowupDisplays(); // v0.4 X: the robbery/recovery lines below read through the display gate
            HoldTraceFixture(() =>
            {
                releaseFollowups();
                foreach (var e in staged)
                {
                    if (e.days != null)
                    {
                        e.key.robberyDays.Clear();
                        e.key.robberyDays.AddRange(e.days);
                        e.key.robberyCounts.Clear();
                        e.key.robberyCounts.AddRange(e.counts);
                        e.key.robberyVersion++;
                    }
                    else if (e.followedHere) { e.key.robberyDays.Clear(); e.key.robberyCounts.Clear(); }
                    if (e.followedHere) Follows.Toggle(FollowKind.Town, e.life.Settlement.ID, e.life.Settlement.Label);
                    e.life.recoveryTicks.Clear();
                    e.life.recoveryTicks.AddRange(e.recov);
                }
                Find.MainTabsRoot.EscapeCurrentTab(playSound: false);
                if (Find.TickManager.CurTimeSpeed != speed) Find.TickManager.CurTimeSpeed = speed;
            });
            if (speed != TimeSpeed.Paused) Find.TickManager.CurTimeSpeed = TimeSpeed.Paused;
            if (Find.TickManager.CurTimeSpeed != TimeSpeed.Paused) throw new InvalidOperationException("Could not pause for the followups cost tour");
            CloseDialogs();
            int today = SimClock.TicksAbs / GenDate.TicksPerDay;
            string firstRobbery = null;
            int firstRobberyTown = -1;
            foreach (Settlement town in towns)
            {
                CompSettlementLife life = comp.StateFor(town.Faction)?.settlements?.FirstOrDefault(s => s?.Settlement == town);
                if (life == null) continue;
                bool followedHere = FollowTownIfAbsent(town);
                FollowKey key = FollowKeyOf(comp, town.ID);
                if (key == null) { if (followedHere) Follows.Toggle(FollowKind.Town, town.ID, town.Label); continue; }
                var days = new List<int>(key.robberyDays ?? new List<int>());
                var counts = new List<int>(key.robberyCounts ?? new List<int>());
                key.robberyDays.Add(today);
                key.robberyCounts.Add(2);
                key.robberyVersion++;
                var recov = new List<int>(life.recoveryTicks ?? new List<int>());
                life.recoveryTicks.Clear();
                life.recoveryTicks.Add(today * GenDate.TicksPerDay + GenDate.TicksPerDay / 2);
                staged.Add((key, days, counts, life, recov, followedHere));
                string line = Follows.RobberyLine(key, SimClock.TicksAbs);
                if (!line.NullOrEmpty() && firstRobbery == null) { firstRobbery = line; firstRobberyTown = town.ID; }
            }
            if (staged.Count == 0 || firstRobbery == null) throw new InvalidOperationException("The staged followup summaries produced no line");
            // Time the page's own resolution work: matters build plus robbery/recovery line resolution per iteration.
            const int iters = 200;
            double t0 = Time.realtimeSinceStartupAsDouble;
            long a0 = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < iters; i++)
            {
                LivingWorld.OpenMatters.Build(SimClock.TicksAbs);
                foreach (var e in staged)
                {
                    Follows.RobberyLine(e.key, SimClock.TicksAbs);
                    RecoveredText(e.life.recoveryTicks[^1], e.life.Settlement);
                }
            }
            double ms = (Time.realtimeSinceStartupAsDouble - t0) * 1000.0 / iters;
            long bytes = (GC.GetAllocatedBytesForCurrentThread() - a0) / iters;
            Log.Message($"[LivingWorld:ui] followups cost: {staged.Count} towns x {iters} iterations: {ms:F2} ms/iter, {bytes} B/iter (matters build + line resolution)");
            MovementChecks.Require(ms < 25, $"the followups row resolution costs {ms:F2} ms per iteration");
            MovementChecks.Require(bytes < 262144, $"the followups row resolution allocates {bytes} B per iteration");
            var page = OpenRegionPage();
            ExpectTraceRepaint(page, rows => false); // the anniversary reports never complete this step; the observers do
            ExpectFollowup("robbery", firstRobberyTown, firstRobbery);
            Log.Message($"[LivingWorld:ui] followups cost: staged {staged.Count} towns, the page repaints the first robbery row under the observer");
        }


        /// <summary>
        /// The visitor mention lives in the vanilla inspect pane, which has no scoped observer row, so this step asserts
        /// the resolved string itself and hands readiness back on the next frame instead of waiting on a trace repaint.
        /// </summary>
        private static void ReadyWithoutRowRepaint() => nextFrame = MarkReady;
    }
}