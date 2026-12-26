using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace LivingWorld.Testing
{
    /// <summary>
    /// Plan "news", wave Q (specs/legibility.md): the open matters (L1 from records, L2 read-only, L3 the page's cadence, L6 prepared for removal, L7 labels, ties and deadlines), fame in words (L4)
    /// and the caravan estimate (L5). Every case runs once, synchronously, at the first hour after the history, on records it fabricates and removes again; the
    /// last line, <c>[LivingWorld:legibility] cases=n/7</c>, fails the plan when a case did not run. Registered before <see cref="NewsChecks"/>, whose last check prepares the world for removal.
    /// </summary>
    public static class LegibilityChecks
    {
        private const string Tag = "[LivingWorld:test] legibility: ";
        private const string Mark = "NEWSTEST";
        private const int Expected = 7;

        private static readonly List<string> problems = new List<string>();
        private static int cases;
        private static bool ran;
        private static List<Settlement> towns;

        private static LivingWorldComponent Comp => LivingWorldComponent.Instance;

        public static void Register()
        {
            WarHistoryChecks.Register();
            if (AutoTest.Plan != "news") return;
            AutoTest.Hourly.Add(Hourly);
            AutoTest.Checks.Add(Final);
        }

        private static void Expect(bool ok, string what)
        {
            if (!ok) problems.Add("legibility: " + what);
        }

        /// <summary>A case: counted when its body ran to its end (an exception is a problem and leaves it uncounted, so the plan fails on both).</summary>
        private static void Run(string name, Action body)
        {
            int before = problems.Count;
            try
            {
                body();
                cases++;
            }
            catch (Exception e)
            {
                problems.Add($"legibility {name}: {e.GetType().Name}: {e.Message}\n{e.StackTrace}");
            }
            Log.Message($"{Tag}case {name}: {(problems.Count == before ? "PASS" : "FAIL")}");
        }

        private static void Hourly()
        {
            LivingWorldComponent comp = Comp;
            if (ran || comp == null || !comp.historyDone) return;
            ran = true;
            comp.RebuildIndexes(seedMissing: true);
            Map map = Neighbourhood.Home;
            if (map == null)
            {
                problems.Add("legibility: no colony on the surface (no case ran)");
                return;
            }
            towns = comp.activeSettlements.Select(c => c.Settlement)
                .Where(s => s.Faction != null && !s.Faction.IsPlayer && s.Tile.Layer == map.Tile.Layer && s.Spawned && s.GetComponent<CompSettlementLife>() is { Active: true })
                .OrderBy(s => Find.WorldGrid.ApproxDistanceInTiles(map.Tile, s.Tile)).ToList();
            if (towns.Count < 4 || towns.Select(s => s.Faction).Distinct().Count() < 2)
            {
                problems.Add($"legibility: the world has {towns.Count} towns of {towns.Select(s => s.Faction).Distinct().Count()} factions, too few to run the cases");
                return;
            }
            Run("1 matters from records", () =>
            {
                WithRecords("1", MattersFromRecords);
                GoneAfterCleanUp();
            });
            Run("2 read-only", () => WithRecords("2", ReadOnly));
            Run("3 region cadence", () => WithRecords("3", RegionCadence));
            Run("4 fame lines", FameLines);
            Run("5 caravan estimate", CaravanEstimate);
            Run("6 prepared", () => WithRecords("6", Prepared));
            Run("7 labels, ties and deadlines", () => WithRecords("7", LabelsAndTies));
        }

        // ---- The records ---------------------------------------------------------------------------------------------

        /// <summary>One fabricated record and what the open matters must make of it: the kind, the sort tick (-1 none) and ids it sorts by, and the target.</summary>
        private sealed class Fab
        {
            public string name;
            public MatterKind kind;
            public int tick, id, id2, id3;
            public GlobalTargetInfo target;
        }

        private static readonly List<Fab> fabs = new List<Fab>();
        private static Settlement townA, townB;
        private static int fabNow;

        /// <summary>Fabricates a record of every kind the page lists (the road contract only when the world has the switch on and none is open), runs the body, and removes them again.</summary>
        private static void WithRecords(string name, Action body)
        {
            LivingWorldComponent comp = Comp;
            townA = towns.First(s => !s.Faction.HostileTo(Faction.OfPlayer));
            townB = towns.First(s => s.Faction.HostileTo(townA.Faction) && s.Faction.HostileTo(Faction.OfPlayer));
            Faction hirer = townA.Faction;
            Map home = Neighbourhood.Home;
            fabNow = Find.TickManager.TicksGame;
            int now = fabNow, day = GenDate.TicksPerDay;
            fabs.Clear();
            var aid = new AidRequest { id = comp.NextId(), settlementId = townA.ID, issuerFactionId = townA.Faction.loadID, settlementName = townA.Label, commodity = Commodities.All[0], wanted = 300f, delivered = 100f, deadlineTicks = now + 5 * day };
            var orphan = new AidRequest { id = comp.NextId(), settlementId = -987654, issuerFactionId = townA.Faction.loadID, settlementName = Mark + " vanished town", commodity = Commodities.All[0], wanted = 80f, delivered = 0f, deadlineTicks = now + 7 * day };
            WarRequest war = null;
            var feudFig = new Figure();
            var orderFig = new Figure();
            Pawn feudPawn = null;
            HireContract hire = null;
            WorldParty band = null, envoy = null;
            RoadContract road = null;
            var dropped = new List<(FactionState state, int index)>();
            bool roadRan = false;
            try
            {
                comp.aidRequests.Add(aid);
                comp.aidRequests.Add(orphan);
                fabs.Add(new Fab { name = "aid", kind = MatterKind.Aid, tick = aid.deadlineTicks, id = aid.id, target = new GlobalTargetInfo(townA) });
                Expect(RowOf(OpenMatters.Build(now), MatterKind.Aid, orphan.id) == null, "orphan aid was listed");
                aid.issuerFactionId = -1;
                Expect(RowOf(OpenMatters.Build(now), MatterKind.Aid, aid.id) == null, "unknown issuer aid was listed");
                aid.issuerFactionId = townA.Faction.loadID;
                war = Demands.AddWarRequest(hirer, townB, 400, 2);
                fabs.Add(new Fab { name = "war request", kind = MatterKind.WarRequest, tick = war.deadlineTicks, id = townB.ID, id2 = war.askerId, id3 = comp.warRequests.IndexOf(war), target = new GlobalTargetInfo(townB) });
                orderFig = new Figure
                {
                    id = comp.NextId(), role = FigureRole.Merchant, factionId = townA.Faction.loadID, homeId = townA.ID, homeName = townA.Label, name = Mark + " orderer",
                    commissionDef = ThingDefOf.Steel, commissionCount = 25, commissionPrice = 150, commissionDue = now + 10 * day,
                };
                comp.figures.Add(orderFig);
                fabs.Add(new Fab { name = "commission", kind = MatterKind.Commission, tick = orderFig.commissionDue, id = orderFig.id, target = new GlobalTargetInfo(townA) });
                feudPawn = PawnGenerator.GeneratePawn(new PawnGenerationRequest(townA.Faction.RandomPawnKind(), townA.Faction, PawnGenerationContext.NonPlayer, forceGenerateNewPawn: true, canGeneratePawnRelations: false));
                Find.WorldPawns.PassToWorld(feudPawn);
                Pawn colonist = home.mapPawns.FreeColonistsSpawned.FirstOrDefault();
                feudFig = new Figure
                {
                    id = comp.NextId(), pawn = feudPawn, role = FigureRole.Warlord, status = FigureStatus.Active, factionId = townA.Faction.loadID, homeId = townA.ID, homeName = townA.Label,
                    name = Mark + " avenger", nemesis = colonist, nemesisName = colonist?.LabelShort ?? "?", avenges = Mark + " a brother",
                };
                comp.figures.Add(feudFig);
                fabs.Add(new Fab { name = "feud", kind = MatterKind.Feud, tick = -1, id = feudFig.id, target = new GlobalTargetInfo(townA) });
                band = WorldParty.Launch(LWPartyDefOf.LW_WarBand, hirer, townA, townB);
                band.strength = 120f;
                hire = new HireContract
                {
                    id = comp.NextId(), hirerId = hirer.loadID, hirerName = hirer.Name, enemyId = townB.Faction.loadID, sourceId = townA.ID, targetId = townB.ID, sourceName = townA.Label,
                    targetName = townB.Label, sentStrength = 120f, quotedStrength = 120f, phase = HirePhase.Marching, bandId = band.ID,
                };
                band.recordId = hire.id;
                comp.hires.Add(hire);
                fabs.Add(new Fab { name = "hire", kind = MatterKind.Hire, tick = now + band.TicksToArrive(), id = hire.id, target = new GlobalTargetInfo(band) });
                Settlement envoyTown = towns.First(s => s.Faction != hirer && !s.Faction.HostileTo(Faction.OfPlayer));
                envoy = WorldParty.Launch(LWPartyDefOf.LW_Envoy, Faction.OfPlayer, (Settlement)home.Parent, envoyTown);
                envoy.targetFactionId = envoyTown.Faction.loadID;
                envoy.mission = (byte)EnvoyMission.PlayerPeace;
                envoy.strength = 10f;
                fabs.Add(new Fab { name = "envoy", kind = MatterKind.Envoy, tick = now + envoy.TicksToArrive(), id = envoy.ID, target = new GlobalTargetInfo(envoy) });
                RoadState st = Roads.State;
                if (RoadContracts.Active && st != null && RoadContracts.OpenContract() == null)
                {
                    road = new RoadContract
                    {
                        id = comp.NextId(), payerTownId = townA.ID, otherTownId = townB.ID, payerFactionId = townA.Faction.loadID, otherFactionId = townB.Faction.loadID, payerTownName = townA.Label,
                        otherTownName = townB.Label, payerName = Mark + " payer", amount = 500, offeredTick = now, deadlineTick = now + 4 * day, phase = RoadContractPhase.Open,
                    };
                    st.contracts.Add(road);
                    roadRan = true;
                    fabs.Add(new Fab { name = "road", kind = MatterKind.Road, tick = road.deadlineTick, id = 0, target = new GlobalTargetInfo(townA) });
                }
                Log.Message($"{Tag}case {name}: records fabricated ({fabs.Count}: {string.Join(", ", fabs.Select(f => f.name))}; road contract ran: {roadRan})");
                // The states of the factions the records name are taken out, as if they had none: a read that makes one is caught by the cases that look (as the arms cases do).
                foreach (Faction f in new[] { hirer, townB.Faction, envoyTown.Faction }.Distinct())
                    if (comp.ExistingStateFor(f) != null) dropped.Add(DropState(f));
                body();
            }
            finally
            {
                for (int i = dropped.Count - 1; i >= 0; i--) RestoreState(dropped[i]);
                comp.aidRequests.Remove(aid);
                comp.aidRequests.Remove(orphan);
                if (war != null) comp.warRequests.Remove(war);
                comp.figures.Remove(orderFig);
                comp.figures.Remove(feudFig);
                if (hire != null) comp.hires.Remove(hire);
                if (road != null) Roads.State?.contracts.Remove(road);
                if (band != null)
                {
                    band.recordId = -1;
                    if (!band.Destroyed) band.Destroy();
                }
                if (envoy != null && !envoy.Destroyed) envoy.Destroy();
                if (feudPawn != null) Find.WorldPawns.RemoveAndDiscardPawnViaGC(feudPawn);
            }
        }

        private static (FactionState state, int index) DropState(Faction f)
        {
            LivingWorldComponent comp = Comp;
            FactionState fs = comp.ExistingStateFor(f);
            int index = comp.factionStates.IndexOf(fs);
            comp.factionStates.RemoveAt(index);
            Traverse.Create(comp).Field<Dictionary<int, FactionState>>("stateById").Value.Remove(f.loadID);
            return (fs, index);
        }

        private static void RestoreState((FactionState state, int index) dropped)
        {
            LivingWorldComponent comp = Comp;
            comp.factionStates.RemoveAll(x => x.factionId == dropped.state.factionId);
            comp.factionStates.Insert(Math.Min(dropped.index, comp.factionStates.Count), dropped.state);
            Traverse.Create(comp).Field<Dictionary<int, FactionState>>("stateById").Value[dropped.state.factionId] = dropped.state;
        }

        private static string Key(Matter m) => $"{m.kind}|{m.what}|{m.dueTick}|{m.sortId}|{m.sortId2}|{m.sortId3}";

        private static string Plain(string s) => s == null ? null : ColoredText.StripTags(s).ToLowerInvariant();

        // ---- L1 ------------------------------------------------------------------------------------------------------

        private static void MattersFromRecords()
        {
            const string c = "L1";
            int now = fabNow;
            List<Matter> all = OpenMatters.Build(now);
            // The rows of the fabricated records are the ones the world's own records did not make: told by what they name.
            var mine = new List<Matter>();
            foreach (Fab f in fabs)
            {
                List<Matter> rows = all.Where(m => m.kind == f.kind && m.sortId == f.id && m.sortId2 == f.id2 && m.sortId3 == f.id3).ToList();
                Expect(rows.Count == 1, $"{c}: {rows.Count} {f.kind} rows for the fabricated {f.name} (id {f.id}), expected 1");
                if (rows.Count != 1) continue;
                Matter m = rows[0];
                mine.Add(m);
                Expect(m.target.IsValid == f.target.IsValid && (!f.target.IsValid || (m.target.HasWorldObject && m.target.WorldObject == f.target.WorldObject)),
                    $"{c}: the {f.name} row points at {(m.target.IsValid ? m.target.ToString() : "nothing")}, expected {(f.target.IsValid ? f.target.ToString() : "nothing")}");
                Expect(m.dueTick == f.tick, $"{c}: the {f.name} row is due at {m.dueTick}, expected {f.tick}");
                Expect(!string.IsNullOrEmpty(m.what), $"{c}: the {f.name} row has no text");
                if (f.name == "aid") Expect(Plain(m.what).Contains("200") && !Plain(m.what).Contains("300"), $"{c}: the aid row reads '{m.what}': it must show the 200 silver still to deliver, not the 300 asked");
                if (f.name == "envoy")
                {
                    WorldParty envoy = WorldParty.All.First(p => p.ID == f.id);
                    int destinationId = envoy.destinationId;
                    try
                    {
                        envoy.destinationId = -1;
                        Matter fallback = RowOf(OpenMatters.Build(now), MatterKind.Envoy, f.id);
                        string faction = Comp.FactionById(envoy.targetFactionId)?.Name ?? "?";
                        string named = "LW_Dipl_EnvoyStillOnTheWay".Translate(faction.Named("FACTION")).Resolve();
                        Expect(fallback != null && Plain(fallback.what) == Plain(named),
                            $"{c}: the envoy row without a known destination reads '{fallback?.what}', expected '{named}'");
                    }
                    finally
                    {
                        envoy.destinationId = destinationId;
                    }
                }
            }
            // Their order is the order of their sort ticks (no tick last, then the kind, then the id), which is not the order of the kinds.
            Func<Fab, (int, int, int, int, int)> order = f => (f.tick < 0 ? int.MaxValue : f.tick, (int)f.kind, f.id, f.id2, f.id3);
            List<Fab> expected = fabs.OrderBy(f => order(f).Item1).ThenBy(f => order(f).Item2).ThenBy(f => order(f).Item3).ThenBy(f => order(f).Item4).ThenBy(f => order(f).Item5).ToList();
            List<(MatterKind, int, int, int)> got = all.Where(m => fabs.Any(f => f.kind == m.kind && f.id == m.sortId && f.id2 == m.sortId2 && f.id3 == m.sortId3)).Select(m => (m.kind, m.sortId, m.sortId2, m.sortId3)).ToList();
            List<(MatterKind, int, int, int)> want = expected.Select(f => (f.kind, f.id, f.id2, f.id3)).ToList();
            Expect(got.SequenceEqual(want), $"{c}: the rows come in the order [{string.Join(", ", got)}], expected [{string.Join(", ", want)}] (by sort tick)");
            Expect(!expected.Select(f => f.kind).SequenceEqual(expected.Select(f => f.kind).OrderBy(k => k)), $"{c}: the fabricated records' sort ticks happen to give the kind order: the case cannot tell a sort by tick from one by kind");
            // The rest of the order is the world's: every row is somewhere in a sorted list.
            for (int i = 1; i < all.Count; i++)
            {
                int a = all[i - 1].dueTick < 0 ? int.MaxValue : all[i - 1].dueTick, b = all[i].dueTick < 0 ? int.MaxValue : all[i].dueTick;
                Expect(a <= b, $"{c}: row {i - 1} ('{all[i - 1].what}', tick {all[i - 1].dueTick}) sorts after row {i} ('{all[i].what}', tick {all[i].dueTick})");
            }
            Matter orderRow = mine.FirstOrDefault(m => m.kind == MatterKind.Commission);
            Expect(orderRow != null && orderRow.due != null && Plain(orderRow.what).Contains("25") && Plain(orderRow.what).Contains(Plain(ThingDefOf.Steel.label)), $"{c}: the commission row reads '{orderRow?.what}' / '{orderRow?.due}'");
            Expect(mine.Any(m => m.kind == MatterKind.Hire && m.due != null) && mine.Any(m => m.kind == MatterKind.Envoy), $"{c}: the hire row has no arrival line, or the envoy row is missing");
        }

        /// <summary>After <see cref="WithRecords"/> has put everything back, no row of a fabricated record is left.</summary>
        private static void GoneAfterCleanUp()
        {
            // By the mark in the text, or by the ids of the records that have a row of their own (the road contract and the war request share theirs with the world's).
            bool Mine(Matter m) => m.what.Contains(Mark) || fabs.Any(f => f.kind == m.kind && f.id == m.sortId && f.kind != MatterKind.Road && f.kind != MatterKind.WarRequest);
            List<Matter> left = OpenMatters.Build(Find.TickManager.TicksGame).Where(Mine).ToList();
            Expect(left.Count == 0, $"L1: {left.Count} rows of the fabricated records are left after the clean-up ({string.Join(" | ", left.Select(m => m.what))})");
            Expect(!Comp.aidRequests.Any(a => a.settlementName != null && a.settlementName.Contains(Mark)) && !Comp.figures.Any(f => f.name != null && f.name.Contains(Mark)), "L1: a fabricated aid request or figure is still in the records after the clean-up");
        }

        // ---- L7 ------------------------------------------------------------------------------------------------------

        private static Matter RowOf(List<Matter> all, MatterKind kind, int id) => all.FirstOrDefault(m => m.kind == kind && m.sortId == id);

        private static void LabelsAndTies()
        {
            const string c = "L7";
            LivingWorldComponent comp = Comp;
            int now = fabNow, day = GenDate.TicksPerDay;
            Figure order = comp.figures.First(f => f.name == Mark + " orderer"), feud = comp.figures.First(f => f.name == Mark + " avenger");
            // The label of a town is its own now; the snapshot is for a town that is gone.
            string oldName = Mark + " old name";
            string orderName = order.homeName, feudName = feud.homeName;
            int orderHome = order.homeId, feudHome = feud.homeId;
            try
            {
                order.homeName = feud.homeName = oldName;
                List<Matter> all = OpenMatters.Build(now);
                Matter o = RowOf(all, MatterKind.Commission, order.id), f = RowOf(all, MatterKind.Feud, feud.id);
                Expect(o != null && Has(o.what, townA.Label) && !Has(o.what, oldName), $"{c}: the commission row reads '{o?.what}': a town that still exists is named by its label now ('{townA.Label}'), not the saved '{oldName}'");
                Expect(f != null && Has(f.what, townA.Label) && !Has(f.what, oldName), $"{c}: the feud row reads '{f?.what}': a town that still exists is named by its label now ('{townA.Label}'), not the saved '{oldName}'");
                order.homeId = feud.homeId = -987654;
                all = OpenMatters.Build(now);
                o = RowOf(all, MatterKind.Commission, order.id);
                f = RowOf(all, MatterKind.Feud, feud.id);
                Expect(o != null && Has(o.what, oldName) && !o.target.IsValid, $"{c}: the commission row of a vanished home reads '{o?.what}': it must keep the saved '{oldName}' and point at nothing");
                Expect(f != null && Has(f.what, oldName) && !f.target.IsValid, $"{c}: the feud row of a vanished home reads '{f?.what}' (target {f?.target}): it must keep the saved '{oldName}' and point at nothing");
            }
            finally
            {
                order.homeName = orderName;
                feud.homeName = feudName;
                order.homeId = orderHome;
                feud.homeId = feudHome;
            }
            // Requests of equal deadline for one target come in the order of the askers' ids, whichever was added first.
            List<Faction> askers = towns.Select(s => s.Faction).Distinct().OrderBy(x => x.loadID).Take(2).ToList();
            Expect(askers.Count == 2, $"{c}: the world has fewer than two factions: the case cannot show the order of askers");
            if (askers.Count == 2)
            {
                int deadline = now + 3 * day + 123;
                var late = new WarRequest { askerId = askers[1].loadID, targetId = townB.ID, enemyId = townA.Faction.loadID, targetName = townB.Label, reward = 100, deadlineTicks = deadline };
                var early = new WarRequest { askerId = askers[0].loadID, targetId = townB.ID, enemyId = townA.Faction.loadID, targetName = townB.Label, reward = 100, deadlineTicks = deadline };
                comp.warRequests.Add(late); // the larger id first
                comp.warRequests.Add(early);
                try
                {
                    List<Matter> ties = OpenMatters.Build(now).Where(m => m.kind == MatterKind.WarRequest && m.dueTick == deadline).ToList();
                    Expect(ties.Count == 2, $"{c}: {ties.Count} rows for two requests of one deadline, expected 2");
                    if (ties.Count == 2)
                        Expect(ties[0].sortId2 == askers[0].loadID && ties[1].sortId2 == askers[1].loadID,
                            $"{c}: equal-deadline requests for one target come asker {ties[0].sortId2} then {ties[1].sortId2}, expected {askers[0].loadID} then {askers[1].loadID} (by asker, not by insertion)");
                }
                finally
                {
                    comp.warRequests.Remove(late);
                    comp.warRequests.Remove(early);
                }
            }
            // A record past its deadline reads overdue and urgent; a commission past its day of delivery is on its way to lapsing, then overdue.
            var pastAid = new AidRequest { id = comp.NextId(), settlementId = townA.ID, issuerFactionId = townA.Faction.loadID, settlementName = townA.Label, commodity = Commodities.All[0], wanted = 60f, delivered = 0f, deadlineTicks = now - day };
            var lapsing = new Figure { id = comp.NextId(), role = FigureRole.Merchant, factionId = townA.Faction.loadID, homeId = townA.ID, homeName = townA.Label, name = Mark + " lapsing", commissionDef = ThingDefOf.Steel, commissionCount = 5, commissionPrice = 10, commissionDue = now - day };
            var lapsed = new Figure { id = comp.NextId(), role = FigureRole.Merchant, factionId = townA.Faction.loadID, homeId = townA.ID, homeName = townA.Label, name = Mark + " lapsed", commissionDef = ThingDefOf.Steel, commissionCount = 5, commissionPrice = 10, commissionDue = now - (Commissions.DueDays + 1) * day };
            comp.aidRequests.Add(pastAid);
            comp.figures.Add(lapsing);
            comp.figures.Add(lapsed);
            try
            {
                List<Matter> all = OpenMatters.Build(now);
                string overdue = "LW_Matter_Overdue".Translate().Resolve();
                Matter a = RowOf(all, MatterKind.Aid, pastAid.id), l1 = RowOf(all, MatterKind.Commission, lapsing.id), l2 = RowOf(all, MatterKind.Commission, lapsed.id);
                Expect(a == null, $"{c}: an aid request past its deadline was listed");
                int lapse = lapsing.commissionDue + Commissions.DueDays * day;
                string lapses = "LW_Matter_Lapses".Translate(Mathf.Max(0, lapse - now).ToStringTicksToPeriod(allowSeconds: false)).Resolve();
                Expect(l1 != null && Plain(l1.due).StartsWith(Plain(lapses)) && l1.dueTick == lapse && !l1.urgent, $"{c}: a commission past its day reads '{l1?.due}' (due {l1?.dueTick}, urgent {l1?.urgent}), expected '{lapses}', due {lapse}, not urgent");
                Expect(l2 != null && Plain(l2.due).StartsWith(Plain(overdue)) && l2.urgent && l2.dueTick == lapsed.commissionDue + Commissions.DueDays * day, $"{c}: a commission that has lapsed reads '{l2?.due}' (urgent {l2?.urgent}, due {l2?.dueTick}), expected '{overdue}', urgent, due {lapsed.commissionDue + Commissions.DueDays * day}");
            }
            finally
            {
                comp.aidRequests.Remove(pastAid);
                comp.figures.Remove(lapsing);
                comp.figures.Remove(lapsed);
            }
        }

        private static bool Has(string text, string part) => text != null && part != null && Plain(text).Contains(Plain(part));

        // ---- L2 ------------------------------------------------------------------------------------------------------

        private static string Signature()
        {
            LivingWorldComponent comp = Comp;
            return string.Join(";", comp.aidRequests.Select(a => $"a{a.id}:{a.settlementId}:{a.wanted}:{a.delivered}:{a.deadlineTicks}:{a.done}"))
                + "|" + string.Join(";", comp.warRequests.Select(w => $"w{w.askerId}:{w.targetId}:{w.enemyId}:{w.reward}:{w.deadlineTicks}:{w.done}"))
                + "|" + string.Join(";", comp.figures.Select(f => $"f{f.id}:{f.status}:{f.commissionDef?.defName}:{f.commissionCount}:{f.commissionPrice}:{f.commissionDue}:{f.visits}:{f.nemesisName}:{f.avenges}:{f.feudReturns}"))
                + "|" + string.Join(";", comp.hires.Select(h => $"h{h.id}:{h.phase}:{h.bandId}:{h.envoyId}:{h.netFee}:{h.completed}:{h.refunded}"))
                + "|" + string.Join(";", comp.tributaries.Select(t => $"t{t.id}:{t.state}:{t.rate}:{t.accrualDays}:{t.accruedSilver}:{t.convoyPartyId}:{t.lastRateTick}"))
                + "|" + string.Join(";", WorldParty.All.Select(p => $"p{p.ID}:{p.Tile}:{p.phase}:{p.siegeUntilTick}:{p.siegeEngagedTick}:{p.recordId}:{p.strength}"));
        }

        private static void ReadOnly()
        {
            const string c = "L2";
            LivingWorldComponent comp = Comp;
            int now = fabNow;
            string Describe(List<Matter> l) => string.Join("\n", l.Select(m => $"{m.kind}|{m.what}|{m.due}|{m.dueTick}|{m.urgent}|{m.target}"));
            int states = comp.factionStates.Count, figures = comp.figures.Count, hires = comp.hires.Count, wars = comp.warRequests.Count, aids = comp.aidRequests.Count, parties = WorldParty.All.Count;
            string before = Signature();
            // The same draw with and without a build.
            Rand.PushState(424242);
            int withoutBuild;
            try
            {
                withoutBuild = Rand.Int;
            }
            finally
            {
                Rand.PopState();
            }
            Rand.PushState(424242);
            int withBuild;
            List<Matter> first;
            try
            {
                first = OpenMatters.Build(now);
                withBuild = Rand.Int;
            }
            finally
            {
                Rand.PopState();
            }
            Expect(withBuild == withoutBuild, $"{c}: building the matters drew a random number (the next draw is {withBuild}, not {withoutBuild})");
            List<Matter> second = OpenMatters.Build(now);
            Expect(first.Count > 0 && Describe(first) == Describe(second), $"{c}: two builds in a row differ ({first.Count} and {second.Count} rows)");
            Expect(Signature() == before, $"{c}: building the matters changed a record or a party");
            Expect(comp.factionStates.Count == states, $"{c}: building the matters made {comp.factionStates.Count - states} faction states (a read must never create one)");
            Expect(comp.figures.Count == figures && comp.hires.Count == hires && comp.warRequests.Count == wars && comp.aidRequests.Count == aids && WorldParty.All.Count == parties, $"{c}: building the matters changed the number of figures, hires, requests or parties");
            foreach (Fab f in fabs.Where(f => f.kind == MatterKind.Hire || f.kind == MatterKind.Envoy)) Expect(first.Any(m => m.kind == f.kind && m.sortId == f.id), $"{c}: no {f.name} row in the first build");
        }

        // ---- L3 ------------------------------------------------------------------------------------------------------

        private static void RegionCadence()
        {
            const string c = "L3";
            LivingWorldTuningDef t = Tuning.T;
            int max = t.regionMattersMax, now = fabNow, rev = Comp.chronicle.Revision;
            var page = new Page_Region();
            try
            {
                float real = 1000f;
                int builds = page.mattersBuilds;
                Expect(page.RefreshMatters(now, real, force: true, revision: rev) && page.mattersBuilds == builds + 1, $"{c}: a forced refresh did not build");
                List<Matter> all = OpenMatters.Build(now);
                Expect(all.Count >= 3, $"{c}: only {all.Count} matters: the case cannot show a cap");
                Expect(page.matters.Count == Math.Min(all.Count, max) && page.matters.Select(m => m.what).SequenceEqual(all.Take(max).Select(m => m.what)) && page.matters.Select(m => m.kind).SequenceEqual(all.Take(max).Select(m => m.kind)),
                    $"{c}: the page holds {page.matters.Count} matters that are not the first {max} of the build ({all.Count})");
                Expect(page.mattersMore == Math.Max(0, all.Count - max), $"{c}: the page says {page.mattersMore} more, expected {Math.Max(0, all.Count - max)}");
                t.regionMattersMax = 2;
                page.RefreshMatters(now, real, force: true, revision: rev);
                Expect(page.matters.Count == 2 && page.mattersMore == all.Count - 2, $"{c}: with room for 2 the page holds {page.matters.Count} and says {page.mattersMore} more, expected 2 and {all.Count - 2}");
                t.regionMattersMax = max;
                builds = page.mattersBuilds;
                Expect(!page.RefreshMatters(now, real + 1f, force: false, revision: rev) && page.mattersBuilds == builds, $"{c}: the same hour, a second later, built again");
                Expect(!page.RefreshMatters(now + GenDate.TicksPerHour, real + 0.1f, force: false, revision: rev) && page.mattersBuilds == builds, $"{c}: a new hour built again within half a second (the throttle)");
                Expect(page.RefreshMatters(now + GenDate.TicksPerHour, real + 0.6f, force: false, revision: rev) && page.mattersBuilds == builds + 1, $"{c}: a new hour half a second later did not build");
                builds = page.mattersBuilds;
                page.OnOpen();
                Expect(page.RefreshMatters(now + GenDate.TicksPerHour, real + 0.7f, force: false, revision: rev) && page.mattersBuilds == builds + 1, $"{c}: opening the page did not build it again within the hour");
                Expect(!page.RefreshMatters(now + GenDate.TicksPerHour, real + 0.8f, force: false, revision: rev), $"{c}: the page built again right after being opened");
                RevisionPath(c, now + GenDate.TicksPerHour, real + 10f);
            }
            finally
            {
                t.regionMattersMax = max;
            }
        }

        /// <summary>
        /// The page's own invalidation path (<see cref="Page_Region.Refresh"/>, what a draw does): a change to the chronicle within the game hour rebuilds the matters (a record
        /// that was added shows), at most once in half a second, and nothing else within the hour does.
        /// </summary>
        private static void RevisionPath(string c, int now, float real)
        {
            LivingWorldComponent comp = Comp;
            ChronicleLog log = comp.chronicle;
            var page = new Page_Region();
            page.Refresh(log, now, real);
            int builds = page.mattersBuilds, count = page.matters.Count + page.mattersMore;
            page.Refresh(log, now, real + 5f);
            Expect(page.mattersBuilds == builds, $"{c}: the page's second draw in the same hour, with the chronicle as it was, built the matters again");
            // A good no open order of the town is about: a second order for one town and good joins the first one's heading.
            CommodityDef free = Commodities.All.First(g => !OpenMatters.Build(now).Any(m => m.tradeKey is { } key && key.TownId == townA.ID && key.Commodity == g));
            var extra = new AidRequest { id = comp.NextId(), settlementId = townA.ID, issuerFactionId = townA.Faction.loadID, settlementName = townA.Label, commodity = free, wanted = 50f, delivered = 0f, deadlineTicks = now + 9 * GenDate.TicksPerDay };
            comp.aidRequests.Add(extra);
            try
            {
                page.Refresh(log, now, real + 6f);
                Expect(page.mattersBuilds == builds + 1, $"{c}: new aid was stale within the hour");
                builds++;
                extra.delivered++;
                page.Refresh(log, now, real + 6.1f);
                Expect(page.mattersBuilds == builds + 1, $"{c}: partial credit did not bypass the throttle");
                builds++;
                log.Revision++; // what a delivery, a completed request or a siege's outcome does to the chronicle
                page.Refresh(log, now, real + 7f);
                Expect(page.mattersBuilds == builds + 1, $"{c}: a chronicle change within the game hour did not rebuild the matters ({page.mattersBuilds - builds} builds)");
                Expect(page.matters.Count + page.mattersMore == count + 1, $"{c}: after the chronicle changed the page holds {page.matters.Count + page.mattersMore} matters, expected {count + 1} (the new request)");
                log.Revision++;
                page.Refresh(log, now, real + 7.1f);
                Expect(page.mattersBuilds == builds + 1, $"{c}: a second chronicle change built the matters again within half a second (the throttle)");
                page.Refresh(log, now, real + 7.7f);
                Expect(page.mattersBuilds == builds + 2, $"{c}: a chronicle change half a second after the last build did not rebuild the matters ({page.mattersBuilds - builds} builds)");
                page.Refresh(log, now, real + 8f);
                page.Refresh(log, now, real + 9f);
                Expect(page.mattersBuilds == builds + 2, $"{c}: the page built the matters again on a draw after the change was shown ({page.mattersBuilds - builds - 2} more)");
            }
            finally
            {
                comp.aidRequests.Remove(extra);
            }
        }

        // ---- L6 ------------------------------------------------------------------------------------------------------

        private static void Prepared()
        {
            const string c = "L6";
            LivingWorldComponent comp = Comp;
            int now = fabNow;
            Expect(OpenMatters.Build(now).Count > 0, $"{c}: nothing to show before the game is prepared (the case cannot show the guard)");
            int rev = Comp.chronicle.Revision;
            var page = new Page_Region();
            page.RefreshMatters(now, 1000f, force: true, revision: rev);
            Expect(page.matters.Count > 0, $"{c}: the page holds nothing before the game is prepared");
            bool was = comp.preparedForRemoval;
            comp.preparedForRemoval = true;
            try
            {
                Expect(OpenMatters.Build(now).Count == 0, $"{c}: a game prepared for removal still lists matters");
                page.RefreshMatters(now, 1001f, force: true, revision: rev);
                Expect(page.matters.Count == 0 && page.mattersMore == 0, $"{c}: an open page of a game prepared for removal still holds {page.matters.Count} matters");
            }
            finally
            {
                comp.preparedForRemoval = was;
            }
        }

        // ---- L4 ------------------------------------------------------------------------------------------------------

        private static void FameLines()
        {
            const string c = "L4";
            LivingWorldComponent comp = Comp;
            Map home = Neighbourhood.Home;
            bool pricesWas = LivingWorldMod.Stored.marketPrices, partiesWas = LivingWorldMod.Stored.worldParties;
            var checkedTowns = new List<CompSettlementLife>();
            try
            {
                LivingWorldMod.Stored.marketPrices = true;
                LivingWorldMod.Stored.worldParties = true;
                // One town that may send visitors and one that may not (when the world has them): the visits clause is checked both ways.
                CompSettlementLife inTown = comp.activeSettlements.FirstOrDefault(s => Neighbours.Eligible(s, home));
                CompSettlementLife outTown = comp.activeSettlements.FirstOrDefault(s => !Neighbours.Eligible(s, home));
                Log.Message($"{Tag}case 4: towns checked: may send visitors {inTown?.Settlement.Label ?? "none in the world"}, may not {outTown?.Settlement.Label ?? "none in the world"}");
                foreach (CompSettlementLife a in new[] { inTown, outTown })
                {
                    if (a == null) continue;
                    checkedTowns.Add(a);
                    FameOf(c, a, Neighbours.Eligible(a, home));
                }
                Expect(checkedTowns.Count > 0, $"{c}: no town to check");
                FameLeavesCache(c, checkedTowns[0], checkedTowns.Count > 1 ? checkedTowns[1] : checkedTowns[0], home);
                // The eligibility is the daily check's own tests.
                int yes = 0, no = 0;
                foreach (CompSettlementLife s in comp.activeSettlements)
                {
                    Faction f = s.Settlement.Faction;
                    bool old = !(f.HostileTo(Faction.OfPlayer) || f.def.permanentEnemy || f.PlayerGoodwill < 0) && Neighbours.CanSendAnyone(f, home)
                               && Find.WorldGrid.ApproxDistanceInTiles(home.Tile, s.Settlement.Tile) <= Neighbourhood.Radius(home.Tile, Neighbours.Range);
                    Expect(Neighbours.Eligible(s, home) == old, $"{c}: {s.Settlement.Label} is {(Neighbours.Eligible(s, home) ? "" : "not ")}eligible, the daily check's tests say {old}");
                    if (old) yes++;
                    else no++;
                }
                Log.Message($"{Tag}case 4: eligible towns {yes}, others {no}");
            }
            finally
            {
                LivingWorldMod.Stored.marketPrices = pricesWas;
                LivingWorldMod.Stored.worldParties = partiesWas;
            }
        }

        /// <summary>
        /// A page or tab never writes <see cref="Neighbourhood"/>'s cache (the simulation reads it: what it holds must not depend on a window being open), and the tab asks whether a
        /// town may send visitors once per town and game hour. The cache is put back as it was.
        /// </summary>
        private static void FameLeavesCache(string c, CompSettlementLife a, CompSettlementLife b, Map home)
        {
            Traverse cache = Traverse.Create(typeof(Neighbourhood));
            Traverse tile = cache.Field("cachedTile"), tick = cache.Field("cachedTick"), reach = cache.Field("cachedReach");
            object tileWas = tile.GetValue(), tickWas = tick.GetValue(), reachWas = reach.GetValue();
            float fameWas = a.fame;
            try
            {
                const float sentinel = -12345f;
                tile.SetValue(PlanetTile.Invalid);
                tick.SetValue(-1);
                reach.SetValue(sentinel);
                a.fame = 0.5f;
                string line = Fame.Line(a);
                Expect(line != null, $"{c}: the line of {a.Settlement.Label} at fame 0.5 is empty: the case cannot show a call");
                bool unchanged = (PlanetTile)tile.GetValue() == PlanetTile.Invalid && (int)tick.GetValue() == -1 && (float)reach.GetValue() == sentinel;
                Expect(unchanged, $"{c}: the town tab's fame line wrote the radius cache (tile {tile.GetValue()}, tick {tick.GetValue()}, reach {reach.GetValue()}: it was left stale on purpose)");
                // The non-storing radius is the radius, and the simulation's own call still stores (so the check above can tell).
                float ui = Neighbourhood.RadiusNoStore(home.Tile, Neighbours.Range);
                Expect((int)tick.GetValue() == -1, $"{c}: RadiusNoStore wrote the cache");
                float sim = Neighbourhood.Radius(home.Tile, Neighbours.Range);
                Expect(Mathf.Approximately(ui, sim) && (int)tick.GetValue() != -1, $"{c}: RadiusNoStore is {ui}, Radius {sim} (the simulation's call stores: tick {tick.GetValue()})");
                // The tab: once per town and game hour.
                var tab = new WITab_SettlementLife();
                int hour = GenDate.TicksPerHour, start = Find.TickManager.TicksGame / hour * hour, checks = tab.visitsChecks;
                bool first = tab.MayVisitThisHour(a, start);
                tab.MayVisitThisHour(a, start + 10);
                tab.MayVisitThisHour(a, start + hour - 1);
                Expect(tab.visitsChecks == checks + 1 && first == Fame.MayVisit(a), $"{c}: three draws in one game hour asked {tab.visitsChecks - checks} times whether {a.Settlement.Label} may send visitors, expected once");
                tab.MayVisitThisHour(a, start + hour);
                Expect(tab.visitsChecks == checks + 2, $"{c}: the next game hour did not ask again ({tab.visitsChecks - checks} asks)");
                if (b != a)
                {
                    tab.MayVisitThisHour(b, start + hour);
                    Expect(tab.visitsChecks == checks + 3, $"{c}: another town in the same hour did not ask again ({tab.visitsChecks - checks} asks)");
                }
            }
            finally
            {
                a.fame = fameWas;
                tile.SetValue(tileWas);
                tick.SetValue(tickWas);
                reach.SetValue(reachWas);
            }
        }

        /// <summary>The lines of one town at the fames the cases name (its fame put back).</summary>
        private static void FameOf(string c, CompSettlementLife a, bool eligible)
        {
            float fameWas = a.fame;
            try
            {
                string label = a.Settlement.Label;
                foreach (float fame in new[] { 0.5f, -0.25f, 1f, 0.049f, 0.05f })
                {
                    a.fame = fame;
                    float want = Mathf.Abs(1f - Fame.PriceMultiplier(a, true));
                    Expect(Mathf.Abs(Fame.PricePercent(a) - want) < 1e-5f, $"{c}: at fame {fame} the price percent is {Fame.PricePercent(a)}, expected {want}");
                    Expect(Fame.Shown(a) == (Mathf.Abs(fame) >= 0.05f), $"{c}: at fame {fame} Shown is {Fame.Shown(a)}");
                    string line = Fame.Line(a), shortLine = Fame.ShortLine(a), price = Fame.PriceLine(a, true);
                    if (!Fame.Shown(a))
                    {
                        Expect(line == null && shortLine == null && price == null, $"{c}: fame {fame} is too small to mention but has lines");
                        continue;
                    }
                    string pct = want.ToStringPercent("0.#"), fameText = fame.ToStringPercent();
                    Expect(Plain(line).Contains(Plain(label)) && Plain(line).Contains(Plain(pct)) && Plain(line).Contains(Plain(fameText)), $"{c}: the line at fame {fame} reads '{line}': it must name {label}, {fameText} and {pct}");
                    string good = "LW_Fame_Good".Translate(pct.Named("PCT")).Resolve(), bad = "LW_Fame_Bad".Translate(pct.Named("PCT")).Resolve();
                    Expect(Plain(line).Contains(Plain(fame > 0f ? good : bad)) && !Plain(line).Contains(Plain(fame > 0f ? bad : good)), $"{c}: the line at fame {fame} reads '{line}': the wording must be the {(fame > 0f ? "good" : "bad")} one");
                    string visits = "LW_Fame_Visits".Translate().Resolve();
                    Expect(Plain(line).Contains(Plain(visits)) == (fame > 0f && eligible), $"{c}: the line of {label} at fame {fame} {(Plain(line).Contains(Plain(visits)) ? "has" : "lacks")} the visits clause (good name {fame > 0f}, parties on, eligible {eligible})");
                    Expect(Plain(shortLine).Contains(Plain(label)) && Plain(shortLine).Contains(Plain(fameText)), $"{c}: the short line at fame {fame} reads '{shortLine}': it must name {label} and {fameText}");
                    string better = "LW_Fame_Price".Translate(label.Named("TOWN"), fameText.Named("FAME"), pct.Named("PCT")).Resolve(), worse = "LW_Fame_PriceBad".Translate(label.Named("TOWN"), fameText.Named("FAME"), pct.Named("PCT")).Resolve();
                    Expect(price == (fame > 0f ? better : worse) && Fame.PriceLine(a, false) == price, $"{c}: the price line at fame {fame} reads '{price}' (selling '{Fame.PriceLine(a, false)}'), expected '{(fame > 0f ? better : worse)}'");
                }
                foreach ((float fame, float percent) in new[] { (0.5f, 0.04f), (-0.25f, 0.02f), (1f, 0.08f) })
                {
                    a.fame = fame;
                    Expect(Mathf.Abs(Fame.PricePercent(a) - percent) < 1e-5f, $"{c}: at fame {fame} the price moves {Fame.PricePercent(a)}, expected {percent}");
                }
                // Prices off: no price clause.
                a.fame = 0.5f;
                LivingWorldMod.Stored.marketPrices = false;
                string off = Fame.Line(a), offShort = Fame.ShortLine(a), pctOff = Fame.PricePercent(a).ToStringPercent("0.#");
                Expect(off != null && !Plain(off).Contains(Plain("LW_Fame_Good".Translate(pctOff.Named("PCT")).Resolve())) && !Plain(offShort).Contains(Plain("LW_Fame_ShortGood".Translate(pctOff.Named("PCT")).Resolve())),
                    $"{c}: with market prices off the lines '{off}' / '{offShort}' still speak of prices");
                LivingWorldMod.Stored.marketPrices = true;
            }
            finally
            {
                a.fame = fameWas;
            }
        }

        // ---- L5 ------------------------------------------------------------------------------------------------------

        private static void CaravanEstimate()
        {
            const string c = "L5";
            Map home = Neighbourhood.Home;
            int n = 0, reachable = 0;
            foreach (Settlement s in towns)
            {
                CaravanEta.Estimate e = CaravanEta.FromHome(s.Tile);
                (Map map, bool reach) = Tributaries.ColonyFor(s);
                Expect(e.home == map && e.reachable == reach, $"{c}: for {s.Label} the estimate's home is {e.home?.Parent?.Label} (reachable {e.reachable}), the colony it deals with is {map?.Parent?.Label} (reachable {reach})");
                if (e.home != null) Expect(e.ticks == CaravanEta.Ticks(Find.WorldGrid.ApproxDistanceInTiles(s.Tile, e.home.Tile)), $"{c}: for {s.Label} the estimate is {e.ticks} ticks, expected {CaravanEta.Ticks(Find.WorldGrid.ApproxDistanceInTiles(s.Tile, e.home.Tile))}");
                n++;
                if (e.reachable) reachable++;
            }
            Expect(n > 0 && reachable > 0, $"{c}: {reachable} of {n} towns can be reached from the colony: the case cannot show the estimate");
            Expect(!CaravanEta.FromHome(PlanetTile.Invalid).Valid, $"{c}: an invalid tile has an estimate");
            Expect(CaravanEta.FromHome(home.Tile).Valid, $"{c}: the colony's own tile has no estimate");
            var others = Find.WorldGrid.PlanetLayers.Values.Where(l => l != home.Tile.Layer).ToList();
            if (others.Count > 0)
            {
                foreach (PlanetLayer layer in others)
                    Expect(!CaravanEta.FromHome(new PlanetTile(0, layer)).Valid, $"{c}: a tile on the layer {layer.Def?.defName} (not the colony's) has an estimate");
                Log.Message($"{Tag}case 5: layer: checked {others.Count} other layers");
            }
            else Log.Message(Tag + "case 5: layer: skipped (one layer)");
        }

        // ---- End -----------------------------------------------------------------------------------------------------

        private static IEnumerable<string> Final()
        {
            Log.Message($"[LivingWorld:legibility] cases={cases}/{Expected}");
            if (cases != Expected) problems.Add($"legibility: {cases} of {Expected} cases ran (a case did not run: the plan is not wired, or the world had too few towns)");
            return problems;
        }
    }
}
