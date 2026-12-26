using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;
using Verse.AI.Group;

namespace LivingWorld.Testing
{
    /// <summary>
    /// Military aid from a real town (specs/aid.md), cases a0-a13 (normal; a1 and a4b also in hospitality and spaceports). Each runs in
    /// <see cref="AidCase"/> inside one <see cref="Isolation"/>, on an <see cref="AidRig"/> of its own, and what it spawned (contexts first,
    /// then pawns, corpses, pods, lords, parties) is removed after it. a9 straddles the halfway reload.
    /// </summary>
    public static partial class BridgeChecks
    {
        private const string AidTag = "[LivingWorld:test] aid ";
        private static bool aidStarted;
        private static int aidRan, aidFailed;
        private static readonly List<string> aidProblems = new List<string>();
        private static readonly List<string> aidSkips = new List<string>();
        private static List<string> aidNow;
        private static string aidSkipNow;

        private static LivingWorldComponent AidComp => LivingWorldComponent.Instance;

        private static int AidExpected => AutoTest.Plan == "normal" ? 21 : 3;

        private static void AidOk(bool ok, string what)
        {
            if (!ok) aidNow.Add(what);
        }

        private static void AidSkip(string why) => aidSkipNow = aidSkipNow == null ? why : aidSkipNow + "; " + why;

        private static bool Near(float a, float b, float tolerance = 0.01f) => Mathf.Abs(a - b) <= tolerance;

        // ---- The driver ----

        private static void AidHourly()
        {
            if (AutoTest.Plan != "normal" && AutoTest.Plan != "hospitality" && AutoTest.Plan != "spaceports") return;
            if (aidStarted || Find.TickManager.TicksGame <= GenDate.TicksPerHour * 4 || AidComp.lastDailyTick < 0) return;
            Map map = Find.AnyPlayerHomeMap;
            if (map == null) return;
            aidStarted = true;
            var factions = new List<Faction>();
            foreach (Faction f in Find.FactionManager.AllFactionsListForReading)
                if (FactionState.IsSimulated(f)) factions.Add(f);
            BridgeStats stats = BridgeStats.Take();
            Isolation isolation = Isolation.Take(map, factions);
            try
            {
                AidCase(map, "a1", () => A1Sourced(map));
                if (AutoTest.Plan == "normal")
                {
                    AidCase(map, "a0", () => A0Wiring(map));
                    AidCase(map, "a0b", () => A0bFailClosed(map));
                    AidCase(map, "a1b", () => A1bRefused(map));
                    AidCase(map, "a1c", () => A1cConfirm(map));
                    AidCase(map, "a2", () => A2Survivors(map));
                    AidCase(map, "a2b", () => A2bPods(map));
                    AidCase(map, "a3", () => A3Floor(map));
                    AidCase(map, "a4", () => A4Tribe(map));
                }
                AidCase(map, "a4b", () => A4bForeign(map));
                if (AutoTest.Plan == "normal")
                {
                    AidCase(map, "a5", () => A5Storyteller(map));
                    AidCase(map, "a5b", () => A5bOneLord(map));
                    AidCase(map, "a6", () => A6Permits(map));
                    AidCase(map, "a11", () => A11Cap(map));
                    AidCase(map, "a12", () => A12CapScope(map));
                    AidCase(map, "a13", A13CounterScope);
                    AidCase(map, "a7", () => A7OffAndRng(map));
                    AidCase(map, "a8", A8Saved);
                    AidCase(map, "a10", () => A10Prepared(map), departedPawns: true);
                }
                TraderCases(map);
                AidCase(map, "safeticks", () => SafeTicksHourly(map));
            }
            finally
            {
                string touched = isolation.Restore();
                if (touched != null) aidProblems.Add("aid isolation: " + touched);
                // The cases made war bands, caravans and returns: every counter they moved is back where it was, or the run's own checks count the tests' work.
                CloseCounters(stats, aidProblems, "aid");
            }
        }

        /// <summary>One case: a throw is that case's failure, and everything it spawned goes.</summary>
        private static void AidCase(Map map, string name, Action run, bool departedPawns = false)
        {
            var mark = AidMark.Take(map, departedPawns);
            aidNow = new List<string>();
            aidSkipNow = null;
            var setAside = new List<(Lord lord, int index)>();
            try
            {
                AidSetAsideHostileLords(map, setAside);
                run();
            }
            catch (Exception e)
            {
                aidNow.Add("threw " + e);
            }
            finally
            {
                try { AidRestoreLords(map, setAside, what => aidNow.Add(what)); }
                catch (Exception e) { aidNow.Add("restoring set-aside lords threw " + e.Message); }
            }
            AidFinish(map, name, mark);
        }

        /// <summary>A part of the day that throws: the parts after it run, one error; in the generated history it stops the run.</summary>
        private static void SafeTicksDaily()
        {
            int errors = AutoTest.ErrorCount, first = AutoTest.FirstErrors.Count;
            var ran = new List<string>();
            void Fault() => throw new InvalidOperationException("daily-step fixture fault");
            LivingWorldComponent.RunStep("safeticks before", () => ran.Add("before"), history: false, day: -7);
            LivingWorldComponent.RunStep("safeticks fault", Fault, history: false, day: -7);
            LivingWorldComponent.RunStep("safeticks after", () => ran.Add("after"), history: false, day: -7);
            int logged = TakeBackErrors(errors, first);
            AidOk(ran.Count == 2 && logged == 1, $"safeticks: {string.Join(",", ran)} ran around a failing part of the day and {logged} errors were logged, expected before,after and 1");
            bool stopped = false;
            try { LivingWorldComponent.RunStep("safeticks history", Fault, history: true, day: -7); }
            catch (InvalidOperationException) { stopped = true; }
            AidOk(stopped, "safeticks: a failing part of the generated history did not stop it");

            var comp = LivingWorldComponent.Instance;
            var factions = Find.FactionManager.AllFactionsListForReading;
            var broken = new Faction { loadID = int.MaxValue - 7 };
            Faction player = Faction.OfPlayer;
            factions.Insert(0, broken);
            factions.Insert(0, null);
            try
            {
                comp.RebuildIndexes(seedMissing: false);
                AidOk(comp.FactionById(broken.loadID) == null && comp.StateFor(broken) == null && comp.FactionById(player.loadID) == player,
                    "safeticks: a missing faction or definition spoiled the index");
            }
            finally
            {
                factions.RemoveRange(0, 2);
                comp.RebuildIndexes(seedMissing: false);
            }
        }

        private static int TakeBackErrors(int errors, int first)
        {
            int logged = AutoTest.ErrorCount - errors;
            while (AutoTest.FirstErrors.Count > first) AutoTest.FirstErrors.RemoveAt(AutoTest.FirstErrors.Count - 1);
            AutoTest.ErrorCount = errors;
            return logged;
        }

        // ---- One group whose arrival throws (the safeticks plan) ----

        private static void SafeTicksHourly(Map map)
        {
            var factions = new List<Faction>();
            foreach (Faction f in Find.FactionManager.AllFactionsListForReading)
                if (FactionState.IsSimulated(f)) factions.Add(f);
            BridgeStats stats = BridgeStats.Take();
            Isolation isolation = Isolation.Take(map, factions);
            try
            {
                SafeTicksArrival();
                SafeTicksDaily();
            }
            finally
            {
                string touched = isolation.Restore();
                if (touched != null) aidProblems.Add("safeticks isolation: " + touched);
                CloseCounters(stats, aidProblems, "safeticks");
            }
        }

        /// <summary>A merchant group whose unload throws once: one error and no exception out of its tick, it waits, then goes home without selling the load twice; the next group sells as ever.</summary>
        private static void SafeTicksArrival()
        {
            FactionState fs = LivingWorldComponent.Instance.factionStates.FirstOrDefault(x => x.faction is { defeated: false, IsPlayer: false } && x.settlements.Count(t => t.Active) >= 2);
            if (fs == null) { aidNow.Add("safeticks: no people with two towns"); return; }
            List<CompSettlementLife> towns = fs.settlements.Where(t => t.Active).Take(2).ToList();
            CompSettlementLife seller = towns[0], buyer = towns[1];
            int good = Commodities.All[0].index, parties = WorldParty.All.Count;
            float stock = buyer.stock[good], trade = buyer.recentTrade;
            float[] imports = (float[])buyer.importsDaily?.Clone();
            LivingWorldSettings settings = LivingWorldMod.Stored;
            var switches = (settings.simulateEconomy, settings.faiths, settings.xenotypes);
            (settings.simulateEconomy, settings.faiths, settings.xenotypes) = (false, false, false); // no trace of this sale in road history, faiths or peoples
            WorldParty Send(float amount)
            {
                WorldParty group = WorldParty.Launch(LWPartyDefOf.LW_Merchants, fs.faction, seller.Settlement, buyer.Settlement);
                group.cargo[good] = amount;
                group.Tile = buyer.Settlement.Tile;
                group.ResumeCrossing();
                return group;
            }
            WorldParty p = null, q = null;
            int errors = AutoTest.ErrorCount, first = AutoTest.FirstErrors.Count;
            try
            {
                PartyWorker_Merchants.TestUnloadThrows = true;
                p = Send(10f);
                p.StepForTest();
                int logged = TakeBackErrors(errors, first);
                AidOk(!PartyWorker_Merchants.TestUnloadThrows && logged == 1, $"safeticks: the unload fault fired={!PartyWorker_Merchants.TestUnloadThrows}, {logged} errors, expected 1");
                AidOk(!p.Destroyed && p.phase == PartyPhase.Outbound && p.cargo.All(x => x <= 0f), "safeticks: the failing group did not stay and wait with its load taken");
                p.StepForTest();
                AidOk(p.phase == PartyPhase.Outbound, "safeticks: the failing group did not wait before its next try");
                p.RetryNowForTest();
                p.StepForTest();
                AidOk(p.phase == PartyPhase.Returning && Mathf.Abs(buyer.stock[good] - stock) <= 0.01f,
                    $"safeticks: after the second try the group is {p.phase}, the buyer has {buyer.stock[good]} and had {stock}");
                q = Send(4f);
                q.StepForTest();
                AidOk(AutoTest.ErrorCount == errors && q.phase == PartyPhase.Returning && Mathf.Abs(buyer.stock[good] - stock - 4f) <= 0.01f,
                    $"safeticks: the next group is {q.phase}, the buyer has {buyer.stock[good]}, expected {stock} + 4");
            }
            finally
            {
                PartyWorker_Merchants.TestUnloadThrows = false;
                TakeBackErrors(errors, first);
                (settings.simulateEconomy, settings.faiths, settings.xenotypes) = switches;
                (buyer.stock[good], buyer.recentTrade, buyer.importsDaily) = (stock, trade, imports);
                if (p is { Destroyed: false }) p.Disband();
                if (q is { Destroyed: false }) q.Disband();
            }
            AidOk(WorldParty.All.Count == parties, $"safeticks: {WorldParty.All.Count - parties} groups are left after the case");
        }

        private static void AidFinish(Map map, string name, AidMark mark)
        {
            try
            {
                mark.Cleanup(map);
            }
            catch (Exception e)
            {
                aidNow.Add("cleanup threw " + e.Message);
            }
            MilitaryAid.TestArrival = null;
            MilitaryAid.TestBesiegedId = -1;
            MilitaryAid.InCommsCall = false;
            MilitaryAid.CommsCaller = null;
            MilitaryAid.LastRefusal = null;
            AidDone(name, aidNow, aidSkipNow);
        }

        private static void AidDone(string name, List<string> problems, string skip)
        {
            aidRan++;
            if (problems.Count > 0)
            {
                aidFailed++;
                string text = string.Join("; ", problems);
                aidProblems.Add($"aid {name}: {text}");
                Log.Message($"{AidTag}{name}: FAIL {text}");
            }
            if (skip != null)
            {
                if (problems.Count == 0) aidSkips.Add(name);
                aidProblems.Add($"aid {name}: SKIP {skip}");
                Log.Message($"{AidTag}{name}: SKIP {skip}");
            }
            else if (problems.Count == 0) Log.Message($"{AidTag}{name}: PASS");
        }

        private static IEnumerable<string> AidChecks()
        {
            if (AutoTest.Plan != "normal" && AutoTest.Plan != "hospitality" && AutoTest.Plan != "spaceports") yield break;
            int expected = AidExpected;
            Log.Message($"[LivingWorld:test] aid cases={aidRan}/{expected} (passed {aidRan - aidFailed - aidSkips.Count}, failed {aidFailed}, skipped {aidSkips.Count}{(aidSkips.Count > 0 ? ": " + string.Join(", ", aidSkips) : "")})");
            if (aidRan < expected) yield return $"aid cases={aidRan}/{expected}" + (aidStarted ? "" : " (they never ran)");
            foreach (string p in aidProblems) yield return p;
        }

        // ---- What a case spawned ----

        /// <summary>The map, lords, contexts and parties as they were before a case, by id (a mark stays good across a reload).</summary>
        internal sealed class AidMark
        {
            private readonly HashSet<int> things = new HashSet<int>(), lords = new HashSet<int>(), contexts = new HashSet<int>(), parties = new HashSet<int>();
            private readonly HashSet<int> fixturePawns = new HashSet<int>();
            private HashSet<Pawn> worldPawns;
            private List<Verse.Battle> battles;

            public static AidMark Take(Map map, bool departedPawns = false)
            {
                var m = new AidMark();
                foreach (Thing t in map.listerThings.AllThings) m.things.Add(t.thingIDNumber);
                foreach (Lord l in map.lordManager.lords) m.lords.Add(l.loadID);
                foreach (IncidentContext c in AidComp.contexts) m.contexts.Add(c.id);
                foreach (WorldParty p in WorldParty.All) m.parties.Add(p.ID);
                if (departedPawns)
                {
                    m.worldPawns = new HashSet<Pawn>(Find.WorldPawns.AllPawnsAliveOrDead);
                    m.battles = Find.BattleLog.Battles.ToList();
                }
                return m;
            }

            /// <summary>Pawn ids this case put on the map: what it destroys or sends off ends up in the world roster,
            /// which outlives the case and the reload.</summary>
            public void TrackPawns(IEnumerable<int> ids)
            {
                foreach (int id in ids) fixturePawns.Add(id);
            }

            /// <summary>Contexts first (so removing the lords writes nothing), then pawns, corpses, pods and skyfallers, lords, parties.</summary>
            public void Cleanup(Map map)
            {
                AidComp.contexts.RemoveAll(c => !contexts.Contains(c.id));
                foreach (Lord l in map.lordManager.lords.ToList())
                    if (!lords.Contains(l.loadID))
                        foreach (Pawn p in l.ownedPawns.ToList())
                            if (!p.Destroyed) p.Destroy();
                foreach (Thing t in map.listerThings.AllThings.ToList())
                {
                    if (t.Destroyed || things.Contains(t.thingIDNumber)) continue;
                    if (t is Pawn || t is Corpse || t is Skyfaller || t.def.category == ThingCategory.Item || t.def.defName.StartsWith("ActiveDropPod", StringComparison.Ordinal)) t.Destroy();
                }
                foreach (Lord l in map.lordManager.lords.ToList())
                    if (!lords.Contains(l.loadID) && map.lordManager.lords.Contains(l)) map.lordManager.RemoveLord(l);
                foreach (WorldParty p in WorldParty.All.ToList())
                    if (!parties.Contains(p.ID)) p.Disband();
                foreach (Pawn p in Find.WorldPawns.AllPawnsAliveOrDead.Where(p => fixturePawns.Contains(p.thingIDNumber)).ToArray())
                    Find.WorldPawns.RemoveAndDiscardPawnViaGC(p);
                if (worldPawns == null) return;

                foreach (Pawn p in Find.WorldPawns.AllPawnsAliveOrDead.Where(p => !worldPawns.Contains(p)).ToArray())
                    Find.WorldPawns.RemoveAndDiscardPawnViaGC(p);
                List<Verse.Battle> log = Find.BattleLog.Battles;
                foreach (LogEntry entry in log.Except(battles).SelectMany(b => b.Entries).ToArray())
                    Find.BattleLog.RemoveEntry(entry);
                // Drop the fixture's battles and reinstate any old ones evicted by the history cap.
                log.Clear();
                log.AddRange(battles);
                if (!worldPawns.SetEquals(Find.WorldPawns.AllPawnsAliveOrDead))
                    throw new InvalidOperationException("fixture cleanup changed the world pawn roster");
            }
        }

        // ---- The rig ----

        /// <summary>
        /// An ally A (simulated, with a leader, at least two eligible reachable towns; or a tribe) made Ally with the colony, hostile to every faction with an
        /// active threat on the map, its cooldowns reset, T1 (nearest) and T2 (farthest) as the towns. Everything it changes is put back by id on
        /// <see cref="Dispose"/> (the rig of a9 is disposed after the reload).
        /// </summary>
        internal sealed class AidRig : IDisposable
        {
            public Map map;
            public Faction A;
            public CompSettlementLife T1, T2;
            public float d1, d2;
            public Pawn N;
            private readonly List<(int a, int b, int goodwill, FactionRelationKind kind)> relations = new List<(int, int, int, FactionRelationKind)>();
            private readonly List<(int id, float garrison, float unrest, float population)> towns = new List<(int, float, float, float)>();
            private readonly float aidShare, aidReserve, aidMinPoints, aidReachFoot, aidReachAir, aidLevyUnrest, traderReach;
            private readonly int traderMaxTowns;
            private readonly bool aidSetting, partiesSetting, caravansSetting;
            private readonly int deeds, aidTick, traderTick;
            private int factionId, tempNegotiatorId = -1;

            /// <summary>The spawned colonist's id when the colony had no negotiator of its own; -1 otherwise.</summary>
            internal int TempNegotiatorId => tempNegotiatorId;

            private AidRig()
            {
                LivingWorldTuningDef t = Tuning.T;
                aidShare = t.aidShare;
                aidReserve = t.aidReserve;
                aidMinPoints = t.aidMinPoints;
                aidReachFoot = t.aidReachFoot;
                aidReachAir = t.aidReachAir;
                aidLevyUnrest = t.aidLevyUnrest;
                traderReach = t.traderRequestReach;
                traderMaxTowns = t.traderRequestMaxTowns;
                caravansSetting = LivingWorldMod.Settings.requestedCaravansWalk;
                aidSetting = LivingWorldMod.Settings.aidFromTowns;
                partiesSetting = LivingWorldMod.Settings.worldParties;
                deeds = AidComp.deeds.Count;
            }

            private AidRig(Faction a) : this()
            {
                A = a;
                factionId = a.loadID;
                aidTick = a.lastMilitaryAidRequestTick;
                traderTick = a.lastTraderRequestTick;
            }

            // Fixture selection uses the faction defs so a broken aid classifier cannot hide the tribal cases.
            public static bool Usable(Faction f, Map map, bool tribe) =>
                FactionState.IsSimulated(f) && f.leader != null && f.def.canRequestMilitaryAid && !f.def.permanentEnemy && f != Faction.OfEmpire && (f.def.techLevel < TechLevel.Industrial) == tribe
                && f.def.pawnGroupMakers != null && f.def.pawnGroupMakers.Any(m => m.kindDef == PawnGroupKindDefOf.Combat)
                && f.def.allowedArrivalTemperatureRange.ExpandedBy(-4f).Includes(map.mapTemperature.SeasonalTemp)
                && AidComp.ExistingStateFor(f) != null;

            public static List<(CompSettlementLife s, float d)> TownsOf(Faction f, Map map) =>
                (AidComp.ExistingStateFor(f)?.settlements ?? new List<CompSettlementLife>())
                    .Where(s => s.Active && s.Settlement.Faction == f && !SettlementOps.Protected(s.Settlement)
                        && !WorldParty.All.Any(p => p.Besieging && p.Destination == s.Settlement)
                        && Find.WorldReachability.CanReach(s.Settlement.Tile, map.Tile))
                    .Select(s => (s, d: Find.WorldGrid.ApproxDistanceInTiles(s.Settlement.Tile, map.Tile))).OrderBy(x => x.d).ThenBy(x => x.s.Settlement.ID).ToList();

            public static Pawn Negotiator(Map map) =>
                map.mapPawns.FreeColonistsSpawned.FirstOrDefault(p => !p.Downed && p.skills != null && !p.skills.GetSkill(SkillDefOf.Social).TotallyDisabled);

            /// <summary>The colony may have no one left who can negotiate (the run's raids): a colonist for the case alone, gone again on <see cref="Dispose"/>.</summary>
            private static Pawn TempNegotiator(Map map)
            {
                for (int i = 0; i < 8; i++)
                {
                    Pawn p = TestPeople.New(PawnKindDefOf.Colonist, Faction.OfPlayer);
                    if (p.skills == null || p.skills.GetSkill(SkillDefOf.Social).TotallyDisabled)
                    {
                        DiscardGeneratedPawn(p);
                        continue;
                    }
                    GenSpawn.Spawn(p, CellFinder.RandomClosewalkCellNear(map.Center, map, 12), map);
                    return p;
                }
                return null;
            }

            /// <summary>Destroy a generated temporary and drop it from the world roster, so a rejected or abandoned
            /// one cannot ride the halfway save into later cases.</summary>
            internal static void DiscardGeneratedPawn(Pawn p)
            {
                if (p == null || p.Destroyed) return;
                p.Destroy();
                Find.WorldPawns.RemoveAndDiscardPawnViaGC(p);
            }

            /// <summary>Why the last <see cref="Make"/> found nobody, for the failure line.</summary>
            public static string WhyNot = "";

            /// <summary>A faction that sells caravans on request: some kind of its own that needs no title.</summary>
            public static bool SendsCaravans(Faction f) => f.def.canRequestTraders && f.def.caravanTraderKinds != null && f.def.caravanTraderKinds.Any(k => k.requestable && k.TitleRequiredToTrade == null);

            public static AidRig Make(Map map, bool tribe = false, bool traders = false, bool comms = false)
            {
                WhyNot = "";
                Pawn temp = null, n = Negotiator(map);
                if (n == null) n = temp = TempNegotiator(map);
                if (n == null)
                {
                    WhyNot = "no colonist can negotiate";
                    return null;
                }
                var tried = new List<string>();
                foreach (Faction f in Find.FactionManager.AllFactionsListForReading.Where(x => Usable(x, map, tribe) && (!traders || SendsCaravans(x))).OrderBy(x => x.HostileTo(Faction.OfPlayer) ? 1 : 0).ThenBy(x => x.loadID).ToList())
                {
                    if (n.Destroyed) n = temp = TempNegotiator(map); // the one a rig that was let go took with it
                    if (n == null) break;
                    var towns = TownsOf(f, map);
                    if (towns.Count < (tribe ? 1 : 2) || (!tribe && !(towns[0].d < towns[towns.Count - 1].d)))
                    {
                        tried.Add($"{f.Name}: {towns.Count} towns in reach");
                        continue;
                    }
                    if ((tribe || comms) && !PawnsArrivalModeDefOf.EdgeWalkIn.Worker.CanUseWith(new IncidentParms { target = map, faction = f, raidStrategy = RaidStrategyDefOf.ImmediateAttackFriendly }))
                    {
                        tried.Add($"{f.Name}: no walk-in");
                        continue;
                    }
                    var rig = new AidRig(f) { map = map, N = n, T1 = towns[0].s, d1 = towns[0].d, tempNegotiatorId = temp?.thingIDNumber ?? -1 };
                    if (!tribe)
                    {
                        rig.T2 = towns[towns.Count - 1].s;
                        rig.d2 = towns[towns.Count - 1].d;
                    }
                    rig.Prepare();
                    if ((comms || tribe) && NeutralGroupIncidentUtility.AnyBlockingHostileLord(map, f))
                    {
                        tried.Add($"{f.Name}: hostile visitor lord blocks comms");
                        rig.Dispose();
                        continue;
                    }
                    // The storyteller's own filter must take the faction with nothing of ours in the way (vanilla's), or a5 proves nothing of ours.
                    if (!tribe && !traders && !VanillaFilter(f, map))
                    {
                        tried.Add($"{f.Name}: vanilla's filter refuses it");
                        rig.Dispose();
                        continue;
                    }
                    rig.SetReach(tribe ? rig.d1 + 1f : (rig.d1 + rig.d2) / 2f);
                    return rig;
                }
                WhyNot = $"{Find.FactionManager.AllFactionsListForReading.Count(x => Usable(x, map, tribe) && (!traders || SendsCaravans(x)))} usable factions ({string.Join("; ", tried)})";
                DiscardGeneratedPawn(temp);
                return null;
            }

            /// <summary>A rig on a given town (a held free town): its faction is the ally.</summary>
            public static AidRig ForTown(Map map, Settlement town)
            {
                Pawn temp = null, n = Negotiator(map);
                if (n == null) n = temp = TempNegotiator(map);
                if (n == null || town.Faction == null) return null;
                var rig = new AidRig(town.Faction) { map = map, N = n, T1 = town.GetComponent<CompSettlementLife>(), tempNegotiatorId = temp?.thingIDNumber ?? -1 };
                rig.d1 = Find.WorldGrid.ApproxDistanceInTiles(town.Tile, map.Tile);
                rig.Prepare();
                rig.SetReach(rig.d1 + 1f);
                return rig;
            }

            public static bool VanillaFilter(Faction f, Map map)
            {
                IncidentParms parms = StorytellerUtility.DefaultParmsNow(IncidentDefOf.RaidFriendly.category, map);
                var vanilla = new IncidentWorker_RaidFriendly { def = IncidentDefOf.RaidFriendly };
                return vanilla.FactionCanBeGroupSource(f, parms);
            }

            private void Prepare()
            {
                MakeAlly();
                A.lastMilitaryAidRequestTick = -9999999;
                A.lastTraderRequestTick = -9999999;
                foreach (Faction x in ThreatFactions(map))
                    if (x != A && !A.HostileTo(x)) SetRelation(A, x, -100, FactionRelationKind.Hostile);
            }

            public void SetTraderReach(float tiles) => Tuning.T.traderRequestReach = tiles;

            /// <summary>Request trader, from the faction's own dialog.</summary>
            public DiaOption TraderOption()
            {
                RequestedTraders.LastKindNode = null;
                DiaNode root = FactionDialogMaker.FactionDialogFor(N, A);
                string label = "RequestTrader".Translate(-Faction.OfPlayer.CalculateAdjustedGoodwillChange(A, -15)).Resolve();
                return root.options.FirstOrDefault(o => TextOf(o).StartsWith(label, StringComparison.Ordinal));
            }

            public void MakeAlly() => SetRelation(A, Faction.OfPlayer, 100, FactionRelationKind.Ally);

            public static List<Faction> ThreatFactions(Map map) =>
                map.attackTargetsCache.TargetsHostileToColony.Where(t => GenHostility.IsActiveThreatToPlayer(t)).Select(t => ((Thing)t).Faction).Where(x => x != null).Distinct().ToList();

            public void SetReach(float tiles)
            {
                Tuning.T.aidReachAir = tiles;
                Tuning.T.aidReachFoot = tiles;
            }

            /// <summary>The town that shares T1's distance (within a hundredth of a tile) after <see cref="ReachOnlyT1"/> found no room to cut the reach between them.</summary>
            public CompSettlementLife TiedWithT1;

            /// <summary>
            /// The reach is cut between T1 and the next nearest of the ally's towns, so a plan after the debit has T1 alone to name (a town zeroed by <see cref="Garrisons"/> that is
            /// still in reach would be named instead). False, reach unchanged, when another town stands as far as T1 (<see cref="TiedWithT1"/>).
            /// </summary>
            public bool ReachOnlyT1()
            {
                TiedWithT1 = null;
                float dNext = float.MaxValue;
                CompSettlementLife next = null;
                foreach ((CompSettlementLife s, float d) in TownsOf(A, map))
                    if (s != T1 && d < dNext)
                    {
                        dNext = d;
                        next = s;
                    }
                if (next == null || dNext > d1 + 0.01f)
                {
                    SetReach(next == null ? d1 + 1f : (d1 + dNext) / 2f);
                    return true;
                }
                TiedWithT1 = next;
                return false;
            }

            /// <summary>The garrisons of A's towns: T1 and T2 as given (both at population 100, so the target they keep home is small), every other town of A empty.</summary>
            public void Garrisons(float t1, float t2 = 0f)
            {
                foreach (CompSettlementLife s in AidComp.ExistingStateFor(A).settlements)
                {
                    Touch(s);
                    s.garrison = 0f;
                }
                SetTown(T1, t1);
                if (T2 != null) SetTown(T2, t2);
            }

            private void SetTown(CompSettlementLife s, float garrison)
            {
                Touch(s);
                s.population = 100f;
                s.garrison = garrison;
            }

            public void Touch(CompSettlementLife s)
            {
                if (!towns.Any(t => t.id == s.Settlement.ID)) towns.Add((s.Settlement.ID, s.garrison, s.unrest, s.population));
            }

            public void SetRelation(Faction a, Faction b, int goodwill, FactionRelationKind kind)
            {
                foreach ((Faction x, Faction y) in new[] { (a, b), (b, a) })
                    if (!relations.Any(r => r.a == x.loadID && r.b == y.loadID)) relations.Add((x.loadID, y.loadID, x.RelationWith(y).baseGoodwill, x.RelationWith(y).kind));
                Put(a, b, goodwill, kind);
            }

            /// <summary>The relation's own fields, both ways. Not announced (<c>Notify_RelationKindChanged</c>): that makes every pawn of both factions on a map
            /// look for a new job, which a pawn in a half-set-up test group (the rope swap's chicken) answers with an error.</summary>
            internal static void Put(Faction a, Faction b, int goodwill, FactionRelationKind kind)
            {
                FactionRelation ab = a.RelationWith(b), ba = b.RelationWith(a);
                ab.baseGoodwill = ba.baseGoodwill = goodwill;
                ab.kind = ba.kind = kind;
            }

            internal static string TextOf(DiaOption o) => (string)Traverse.Create(o).Field("text").GetValue();

            /// <summary>The comms console's military aid option, from the faction's own dialog.</summary>
            public DiaOption Option()
            {
                MilitaryAid.LastOption = null;
                DiaNode root = FactionDialogMaker.FactionDialogFor(N, A);
                string label = "RequestMilitaryAid".Translate(-Faction.OfPlayer.CalculateAdjustedGoodwillChange(A, -25)).Resolve();
                return root.options.FirstOrDefault(o => TextOf(o).StartsWith(label, StringComparison.Ordinal));
            }

            public void Dispose()
            {
                LivingWorldTuningDef t = Tuning.T;
                t.aidShare = aidShare;
                t.aidReserve = aidReserve;
                t.aidMinPoints = aidMinPoints;
                t.aidReachFoot = aidReachFoot;
                t.aidReachAir = aidReachAir;
                t.aidLevyUnrest = aidLevyUnrest;
                t.traderRequestReach = traderReach;
                t.traderRequestMaxTowns = traderMaxTowns;
                LivingWorldMod.Settings.requestedCaravansWalk = caravansSetting;
                LivingWorldMod.Settings.aidFromTowns = aidSetting;
                LivingWorldMod.Settings.worldParties = partiesSetting;
                LivingWorldComponent comp = AidComp;
                foreach ((int a, int b, int goodwill, FactionRelationKind kind) in relations)
                {
                    Faction fa = comp.FactionById(a), fb = comp.FactionById(b);
                    if (fa == null || fb == null) continue;
                    FactionRelation r = fa.RelationWith(fb);
                    r.baseGoodwill = goodwill;
                    r.kind = kind;
                }
                foreach ((int id, float garrison, float unrest, float population) in towns)
                    if (LivingWorldComponent.WorldObjectById(id) is Settlement s && s.GetComponent<CompSettlementLife>() is CompSettlementLife life)
                    {
                        life.garrison = garrison;
                        life.unrest = unrest;
                        life.population = population;
                    }
                Faction f = comp.FactionById(factionId);
                if (f != null)
                {
                    f.lastMilitaryAidRequestTick = aidTick;
                    f.lastTraderRequestTick = traderTick;
                }
                if (comp.deeds.Count > deeds) comp.deeds.RemoveRange(deeds, comp.deeds.Count - deeds);
                if (tempNegotiatorId >= 0)
                {
                    foreach (Map m in Find.Maps)
                        foreach (Pawn p in m.mapPawns.AllPawnsSpawned.ToList())
                            if (p.thingIDNumber == tempNegotiatorId && !p.Destroyed) DiscardGeneratedPawn(p);
                    tempNegotiatorId = -1;
                }
            }
        }

        // ---- Calls and what they leave ----

        private sealed class AidCall
        {
            public DiaOption option;
            public IncidentContext ctx;
            public Lord lord;
            public List<Pawn> pawns;
            public DiaNode node;
        }

        /// <summary>The click of an option as the dialog does it: the confirm node's first option when the option only links to it; then the late bind or the link.</summary>
        private static DiaNode AidClick(DiaOption opt)
        {
            DiaOption target = opt;
            if (opt.action == null && opt.link != null && opt.link.options.Count == 2 && opt.link.options[0].action != null) target = opt.link.options[0];
            target.action?.Invoke();
            return target.linkLateBind != null ? target.linkLateBind() : target.link;
        }

        private static void CheckVanillaAidCall(AidRig rig, string guard)
        {
            DiaOption option = rig.Option();
            if (option == null || option.disabled)
            {
                AidOk(false, $"{guard}: no enabled vanilla option ({option?.disabledReason})");
                return;
            }
            int contexts = AidComp.contexts.Count;
            int previousTick = rig.A.lastMilitaryAidRequestTick;
            AidClick(option);
            int requestTick = rig.A.lastMilitaryAidRequestTick;
            AidOk(requestTick != previousTick && requestTick == Find.TickManager.TicksGame, $"{guard}: clicking did not stamp the vanilla aid cooldown ({previousTick} -> {requestTick})");
            AidOk(AidComp.contexts.Count == contexts, $"{guard}: the call made an aid context");
        }

        private static float PowerOf(IEnumerable<Pawn> pawns) => pawns.Sum(p => p.kindDef?.combatPower ?? 40f);

        private const string StaleRefusal = "a refusal left over from another call";

        /// <summary>The comms call through the option's own action; null (and the case failed) unless it made exactly one Aid context.</summary>
        private static AidCall AidMakeCall(AidRig r, PawnsArrivalModeDef arrival = null, bool arrivalDefault = true)
        {
            LivingWorldComponent comp = AidComp;
            if (arrivalDefault) MilitaryAid.TestArrival = arrival ?? PawnsArrivalModeDefOf.EdgeWalkIn;
            DiaOption opt = r.Option();
            if (opt == null || opt.disabled)
            {
                aidNow.Add($"the option is {(opt == null ? "missing" : "disabled: " + opt.disabledReason)}");
                return null;
            }
            int mark = comp.contexts.Count;
            MilitaryAid.LastRefusal = StaleRefusal; // left by some other caller of CallForAid: a call that goes through is not this refusal
            DiaNode node = AidClick(opt);
            var made = comp.contexts.Skip(mark).Where(c => c.kind == ContextKind.Aid).ToList();
            if (made.Count != 1)
            {
                aidNow.Add($"the call made {made.Count} aid contexts");
                return null;
            }
            Lord lord = r.map.lordManager.lords.FirstOrDefault(l => l.loadID == made[0].lordId);
            if (lord == null)
            {
                aidNow.Add("the context has no lord on the map");
                return null;
            }
            return new AidCall { option = opt, ctx = made[0], lord = lord, pawns = lord.ownedPawns.ToList(), node = node };
        }

        private static List<WorldParty> NewBands(HashSet<int> before, Settlement from) =>
            WorldParty.All.Where(p => !before.Contains(p.ID) && p.kind == LWPartyDefOf.LW_WarBand && p.originId == from.ID).ToList();

        private static List<ChronicleEntry> NewEntries(int mark, ChronicleEventDef def) => AidComp.chronicle.entries.Where(e => e.id > mark && e.def == def).ToList();

        // ---- a0 wiring, a0b fail closed ----

        private static void A0Wiring(Map map)
        {
            LivingWorldTuningDef t = Tuning.T;
            AidOk(t.aidShare > 0f && t.aidShare <= 1f && t.aidReserve >= 0f && t.aidReserve < 1f && t.aidMinPoints > 0f && t.aidReachFoot > 0f && t.aidReachFoot <= t.aidReachAir
                  && t.aidLevyUnrest >= 0f && t.aidLevyUnrest <= 1f, "the tuning breaks an invariant");
            AidOk(MilitaryAid.WorkerSwapped, "the worker was not swapped");
            AidOk(MilitaryAid.CommsPatched, "the comms patches are not both on");
            AidOk(MilitaryAid.CapPatched, "AdjustedRaidPoints is not patched");
            AidOk(IncidentDefOf.RaidFriendly.Worker is IncidentWorker_RaidFriendly_LW, $"the worker is {IncidentDefOf.RaidFriendly.Worker?.GetType().Name}");
            Faction f = Find.FactionManager.AllFactionsListForReading.FirstOrDefault(x => FactionState.IsSimulated(x) && AidComp.ExistingStateFor(x)?.settlements.Any(s => s.Active) == true);
            if (f == null)
            {
                aidNow.Add("no faction with a town");
                return;
            }
            for (int seed = 1; seed <= 20; seed++)
            {
                Rand.PushState(seed);
                Settlement a = Bridge.PickSource(f, map.Tile, needStrength: true);
                Rand.PopState();
                Rand.PushState(seed);
                Settlement b = Bridge.PickSource(f, map.Tile, true, float.MaxValue, null);
                Rand.PopState();
                if (a != b)
                {
                    aidNow.Add($"the 3-argument PickSource and the overload differ from seed {seed}");
                    break;
                }
            }
        }

        private static void A0bFailClosed(Map map)
        {
            // The click of the first run leaves the ally's aid lord on the map; a world where that ally is hostile to the tribe (HAR, VRE) then shows the second
            // run's tribe "hostile visitors present" (vanilla's AnyBlockingHostileLord), so each run is cleaned up on its own.
            foreach (string flag in new[] { nameof(MilitaryAid.CommsPatched), nameof(MilitaryAid.CapPatched) })
            {
                AidMark mark = AidMark.Take(map);
                try
                {
                    A0bWithPatchOff(map, flag);
                }
                finally
                {
                    mark.Cleanup(map);
                }
            }
        }

        /// <summary>One readiness flag off: the tribe's option is vanilla's, and a call from an ally makes no aid context.</summary>
        private static void A0bWithPatchOff(Map map, string flag)
        {
            PropertyInfo patched = typeof(MilitaryAid).GetProperty(flag);
            MethodInfo set = patched.GetSetMethod(nonPublic: true);
            bool was = (bool)patched.GetValue(null);
            set.Invoke(null, new object[] { false });
            try
            {
                using (AidRig b = AidRig.Make(map, tribe: true))
                {
                    if (b == null) AidSkip($"{flag}: no callable tribe: {AidRig.WhyNot}");
                    else
                    {
                        b.Garrisons(500f);
                        DiaOption opt = b.Option();
                        AidOk(opt != null && !opt.disabled && opt.link != null && opt.link.text.RawText == FactionDialogMaker.CantMakeItInTime(b.A, b.N).text.RawText, $"with {flag} off the tribe's option is not vanilla's: {(opt == null ? "no option" : $"disabled {opt.disabled} ('{opt.disabledReason}'), link {(opt.link == null ? "none" : "'" + opt.link.text.RawText + "'")}")}, tribe {b.A.Name} ({b.A.def.defName}, tech {b.A.def.techLevel}), hostile lord {NeutralGroupIncidentUtility.AnyBlockingHostileLord(map, b.A)} [{string.Join("; ", map.lordManager.lords.Where(l => l.faction != null && l.AnyActivePawn).Select(l => $"{l.faction.Name} {l.LordJob?.GetType().Name} hostileToTribe={l.faction.HostileTo(b.A)} hostileToPlayer={l.faction.HostileTo(Faction.OfPlayer)}"))}]");
                    }
                }
                using (AidRig r = AidRig.Make(map, comms: true))
                {
                    if (r == null)
                    {
                        AidSkip($"{flag}: no callable ally: {AidRig.WhyNot}");
                        return;
                    }
                    r.Garrisons(400f);
                    CheckVanillaAidCall(r, $"with {flag} off");
                }
            }
            finally
            {
                set.Invoke(null, new object[] { was });
            }
        }

        // ---- a1 sourced, a1b refused, a1c confirm path ----

        private static void A1Sourced(Map map)
        {
            using AidRig r = AidRig.Make(map);
            if (r == null)
            {
                aidNow.Add("no ally with two towns in reach: " + AidRig.WhyNot);
                return;
            }
            r.Garrisons(300f, 2000f);
            MilitaryAid.AidPlan plan = MilitaryAid.Plan(r.A, map);
            AidOk(plan.state == AidState.Ready && plan.source == r.T1.Settlement, $"the plan is {plan.state} from {plan.source?.Label} ({plan.reason})");
            float sendable = MilitaryAid.Sendable(r.T1, AidComp.ExistingStateFor(r.A)), t2 = r.T2.garrison;
            int goodwill = r.A.PlayerGoodwill, adjusted = Faction.OfPlayer.CalculateAdjustedGoodwillChange(r.A, -25);
            AidCall c = AidMakeCall(r);
            if (c == null) return;
            IncidentContext ctx = c.ctx;
            AidOk(c.lord.LordJob is LordJob_AssistColony && c.lord.faction == r.A, $"the lord is {c.lord.LordJob?.GetType().Name} of {c.lord.faction?.Name}");
            AidOk(ctx.originId == r.T1.Settlement.ID && ctx.partyId == -1, $"origin {ctx.originId} (want {r.T1.Settlement.ID}), party {ctx.partyId}");
            AidOk(Near(ctx.points, ctx.strengthPaid) && ctx.strengthPaid <= sendable + 0.01f && ctx.strengthPaid > 0f, $"points {ctx.points:F1}, paid {ctx.strengthPaid:F1}, sendable {sendable:F1}");
            AidOk(Near(ctx.generatedPower, PowerOf(c.pawns)), $"generated power {ctx.generatedPower:F1}, pawns {PowerOf(c.pawns):F1}");
            AidOk(ctx.callerId == r.N.thingIDNumber, $"caller {ctx.callerId}, negotiator {r.N.thingIDNumber}");
            AidOk(c.node != null && c.node.text.Resolve() != StaleRefusal, "the node after a call that went through shows a refusal that was left over");
            AidOk(Near(r.T1.garrison, 300f - ctx.strengthPaid), $"T1 garrison {r.T1.garrison:F1}, want {300f - ctx.strengthPaid:F1}");
            AidOk(Near(r.T2.garrison, t2), $"T2 garrison {r.T2.garrison:F1}, was {t2:F1}");
            AidOk(r.A.PlayerGoodwill == Mathf.Clamp(goodwill + adjusted, -100, 100), $"goodwill {r.A.PlayerGoodwill}, want {Mathf.Clamp(goodwill + adjusted, -100, 100)}");
            // The debit shows in the next plan: less to send, or too little left (the reason names the garrison that is left). With T1 alone in reach it names T1; a town as far
            // as T1 (a tie) may be named instead.
            bool only = r.ReachOnlyT1();
            if (!only) LWLog.Message($"[aid] a1 tie: {r.TiedWithT1.Settlement.Label} stands as far as {r.T1.Settlement.Label}");
            MilitaryAid.AidPlan again = MilitaryAid.Plan(r.A, map);
            AidOk(again.state == AidState.Ready ? again.sendable < sendable - 0.01f
                    : again.state == AidState.Refused && (again.reason.Contains(Mathf.RoundToInt(r.T1.garrison).ToString()) || (!only && again.reason.Contains(r.TiedWithT1.Settlement.Label))),
                $"a second plan is {again.state} with sendable {again.sendable:F1} (was {sendable:F1}), reason '{again.reason}', garrison {r.T1.garrison:F1}{(only ? "" : " (tie with " + r.TiedWithT1.Settlement.Label + ")")}");
        }

        private static void A1bRefused(Map map)
        {
            using AidRig r = AidRig.Make(map);
            if (r == null)
            {
                aidNow.Add("no ally with two towns in reach: " + AidRig.WhyNot);
                return;
            }
            r.Garrisons(400f, 400f);
            r.SetReach(r.d1 - 1f);
            DiaOption opt = r.Option();
            MilitaryAid.AidPlan plan = MilitaryAid.Plan(r.A, map);
            AidOk(opt != null && opt.disabled && plan.state == AidState.Refused && opt.disabledReason == plan.reason && plan.reason.Contains(r.A.Name), $"reach d1-1: option {(opt == null ? "missing" : opt.disabled ? "disabled" : "enabled")}, plan {plan.state} '{plan.reason}'");
            r.SetReach((r.d1 + r.d2) / 2f);
            MilitaryAid.TestBesiegedId = r.T1.Settlement.ID;
            opt = r.Option();
            plan = MilitaryAid.Plan(r.A, map);
            AidOk(opt != null && opt.disabled && plan.state == AidState.Refused && opt.disabledReason == plan.reason, $"T1 besieged: option {(opt == null ? "missing" : opt.disabled ? "disabled" : "enabled")}, plan {plan.state}");
        }

        private static void A1cConfirm(Map map)
        {
            using AidRig r = AidRig.Make(map);
            if (r == null)
            {
                aidNow.Add("no ally with two towns in reach: " + AidRig.WhyNot);
                return;
            }
            Faction x = Find.FactionManager.AllFactionsListForReading.FirstOrDefault(f => FactionState.IsSimulated(f) && f != r.A && f.HostileTo(Faction.OfPlayer) && f.def.humanlikeFaction && f.def.pawnGroupMakers != null);
            if (x == null)
            {
                AidSkip("no third faction hostile to the colony");
                return;
            }
            r.SetRelation(r.A, x, 0, FactionRelationKind.Neutral);
            Pawn threat = TestPeople.New(x.def.basicMemberKind ?? x.RandomPawnKind(), x);
            IntVec3 cell;
            if (!CellFinder.TryFindRandomCellNear(map.Center, map, 25, c => c.Standable(map) && !c.Roofed(map) && !c.Fogged(map), out cell)) cell = CellFinder.RandomClosewalkCellNear(map.Center, map, 25);
            GenSpawn.Spawn(threat, cell, map);
            if (!GenHostility.IsActiveThreatToPlayer(threat))
            {
                AidSkip("the third faction's pawn is no active threat here");
                return;
            }
            r.Garrisons(400f, 400f);
            MilitaryAid.TestArrival = PawnsArrivalModeDefOf.EdgeWalkIn;
            DiaOption opt = r.Option();
            AidOk(opt != null && !opt.disabled && opt.action == null && opt.link != null && opt.link.options.Count == 2, "the option does not link the confirm node");
            if (opt == null || opt.disabled) return;
            int mark = AidComp.contexts.Count;
            AidClick(opt);
            IncidentContext made = AidComp.contexts.Skip(mark).FirstOrDefault(c => c.kind == ContextKind.Aid);
            AidOk(made != null && made.callerId == r.N.thingIDNumber, made == null ? "the confirm option's action made no aid context" : $"caller {made.callerId}, negotiator {r.N.thingIDNumber}");
        }

        // ---- a2 survivors and the fallen, a2b drop pods ----

        private static void A2Survivors(Map map)
        {
            A2Scenario(map, "half fall", AidCasualties.Half, prep: null, check: (r, c, bands, entries, deeds, garrison) =>
            {
                float expected = c.ctx.strengthPaid * Mathf.Clamp01(c.ctx.exitedPower / c.ctx.generatedPower);
                AidOk(bands.Count == 1 && bands[0].phase == PartyPhase.Returning && Near(bands[0].strength, expected), $"bands {bands.Count}, strength {(bands.Count > 0 ? bands[0].strength.ToString("F2") : "-")}, want {expected:F2}");
                AidOk(entries(LWChronicleDefOf.LW_AllyFellForColony).Any(e => e.worldObjectId == r.T1.Settlement.ID && e.text.Contains(r.T1.Settlement.Label)), "no 'allies fell' entry naming T1");
                AidOk(deeds.Any(d => d.pawn == r.N && d.text.Contains(r.T1.Settlement.Label)), "no deed of the negotiator naming T1");
                if (bands.Count == 1)
                {
                    bands[0].kind.Worker.ArrivedHome(bands[0]);
                    AidOk(Near(r.T1.garrison, garrison + bands[0].strength), $"home: garrison {r.T1.garrison:F2}, want {garrison + bands[0].strength:F2}");
                }
            });
            A2Scenario(map, "all exit", AidCasualties.None, prep: null, check: (r, c, bands, entries, deeds, garrison) =>
            {
                AidOk(bands.Count == 1 && Near(bands[0].strength, c.ctx.strengthPaid), $"bands {bands.Count}, strength {(bands.Count > 0 ? bands[0].strength.ToString("F2") : "-")}, want {c.ctx.strengthPaid:F2}");
                AidOk(entries(LWChronicleDefOf.LW_AllyCameToAid).Count == 1 && entries(LWChronicleDefOf.LW_AllyFellForColony).Count == 0, "the entry is not 'came to aid'");
                AidOk(deeds.Count == 0, "a deed for a group that lost nobody");
            });
            A2Scenario(map, "all killed", AidCasualties.All, prep: null, check: (r, c, bands, entries, deeds, garrison) =>
            {
                AidOk(bands.Count == 0, $"{bands.Count} bands from a group that all fell");
                AidOk(entries(LWChronicleDefOf.LW_AllyFellForColony).Count == 1, "no 'allies fell' entry");
            });
            A2Scenario(map, "worldParties off", AidCasualties.None, prep: () => LivingWorldMod.Settings.worldParties = false, check: (r, c, bands, entries, deeds, garrison) =>
            {
                AidOk(bands.Count == 0 && Near(r.T1.garrison, garrison + c.ctx.strengthPaid), $"bands {bands.Count}, garrison {r.T1.garrison:F2}, want {garrison + c.ctx.strengthPaid:F2}");
            });
            A2Scenario(map, "aidFromTowns off", AidCasualties.None, prep: () => LivingWorldMod.Settings.aidFromTowns = false, check: (r, c, bands, entries, deeds, garrison) =>
            {
                AidOk(bands.Count == 1 && Near(bands[0].strength, c.ctx.strengthPaid), $"bands {bands.Count}, strength {(bands.Count > 0 ? bands[0].strength.ToString("F2") : "-")}, want {c.ctx.strengthPaid:F2}");
            });
            A2Scenario(map, "hostile", AidCasualties.Half, prep: null, hostile: true, check: (r, c, bands, entries, deeds, garrison) =>
            {
                AidOk(entries(LWChronicleDefOf.LW_AllyFellForColony).Count == 0 && entries(LWChronicleDefOf.LW_AllyCameToAid).Count == 0, "an entry for an ally gone hostile");
                AidOk(deeds.Count == 0, "a deed for an ally gone hostile");
            });
        }

        private delegate void A2Check(AidRig r, AidCall c, List<WorldParty> bands, Func<ChronicleEventDef, List<ChronicleEntry>> entries, List<Deed> deeds, float garrisonBeforeExit);

        private enum AidCasualties { None, Half, All }

        private static void A2Scenario(Map map, string what, AidCasualties casualties, Action prep, A2Check check, bool hostile = false)
        {
            AidMark mark = AidMark.Take(map, departedPawns: true);
            try
            {
                A2Fight(map, what, casualties, prep, check, hostile);
            }
            finally
            {
                mark.Cleanup(map);
            }
        }

        private static void A2Fight(Map map, string what, AidCasualties casualties, Action prep, A2Check check, bool hostile)
        {
            int problems = aidNow.Count;
            using AidRig r = AidRig.Make(map, comms: true);
            if (r == null)
            {
                AidSkip($"{what}: no callable ally with two towns in reach: {AidRig.WhyNot}");
                return;
            }
            r.Garrisons(casualties == AidCasualties.Half ? 1000f : 400f);
            AidCall c = AidMakeCall(r);
            if (c == null)
            {
                aidNow[problems] = $"{what}: {aidNow[problems]}";
                return;
            }
            LivingWorldComponent comp = AidComp;
            int n = c.pawns.Count;
            if (n < (casualties == AidCasualties.Half ? 2 : 1))
            {
                AidSkip($"{what}: only {n} pawns came, too few to exercise the casualty split");
                return;
            }
            int k = casualties switch { AidCasualties.All => n, AidCasualties.Half => n / 2, _ => 0 };
            int mark = comp.NextId(), deedCount = comp.deeds.Count;
            var before = new HashSet<int>(WorldParty.All.Select(p => p.ID));
            float garrison = r.T1.garrison;
            prep?.Invoke();
            if (hostile) r.SetRelation(r.A, Faction.OfPlayer, -100, FactionRelationKind.Hostile);
            foreach (Pawn p in c.pawns.Take(k)) p.Kill(null);
            foreach (Pawn p in c.pawns.Skip(k).ToList())
                if (p.Spawned) p.ExitMap(false, Rot4.Invalid);
            int fallen = c.pawns.Take(k).Count(p => p.Dead);
            int exited = c.pawns.Skip(k).Count(p => !p.Dead && !p.Spawned);
            AidOk(fallen == k && exited == n - k, $"{what}: {fallen}/{k} fell, {exited}/{n - k} left alive");
            Log.Message($"{AidTag}a2 {what}: {r.A.Name}, {fallen} fell, {exited} left alive ({string.Join(", ", c.pawns.Select(p => p.ThingID))})");
            AidOk(!map.lordManager.lords.Contains(c.lord), $"{what}: the lord is still there");
            List<WorldParty> bands = NewBands(before, r.T1.Settlement);
            int mine = aidNow.Count;
            check(r, c, bands, def => NewEntries(mark, def), comp.deeds.Skip(deedCount).ToList(), garrison);
            for (int i = mine; i < aidNow.Count; i++) aidNow[i] = $"{what}: {aidNow[i]}";
            foreach (WorldParty p in bands) p.Disband();
            if (hostile) r.MakeAlly();
        }

        /// <summary>
        /// The pods come down and open on the spot: the skyfallers and landed pods of the call are ticked by hand (the game's own tick would let
        /// the allies fight the colony's raiders for an hour first, and a fallen one is a smaller return than the one the case is about).
        /// </summary>
        private static void AidLand(Map map, List<Pawn> pawns, HashSet<int> others)
        {
            for (int i = 0; i < 1000 && !pawns.All(p => p.Spawned); i++)
            {
                foreach (Thing t in map.listerThings.ThingsOfDef(ThingDefOf.DropPodIncoming).ToList())
                    if (!t.Destroyed && !others.Contains(t.thingIDNumber)) t.DoTick();
                foreach (Thing t in map.listerThings.ThingsOfDef(ThingDefOf.ActiveDropPod).ToList())
                    if (!t.Destroyed && !others.Contains(t.thingIDNumber)) t.DoTick();
            }
        }

        /// <summary>Every pod in the air or landed on the map: the ones of the colony's own raids and the like, which a case must leave as they are.</summary>
        private static HashSet<int> PodsOnMap(Map map) =>
            new HashSet<int>(map.listerThings.ThingsOfDef(ThingDefOf.DropPodIncoming).Concat(map.listerThings.ThingsOfDef(ThingDefOf.ActiveDropPod)).Select(t => t.thingIDNumber));

        private static void A2bPods(Map map)
        {
            using AidRig r = AidRig.Make(map);
            if (r == null)
            {
                aidNow.Add("no ally with two towns in reach: " + AidRig.WhyNot);
                return;
            }
            r.Garrisons(400f, 0f);
            // A pod that was in the air before the call: the call's landing must not touch it (its timing, its payload, that it is still in the air).
            Skyfaller other = SkyfallerMaker.SpawnSkyfaller(ThingDefOf.DropPodIncoming, ThingDefOf.Silver, CellFinder.RandomClosewalkCellNear(map.Center, map, 12), map);
            other.ticksToImpact = 100000;
            int ticks = other.ticksToImpact;
            HashSet<int> others = PodsOnMap(map);
            AidCall c = AidMakeCall(r, PawnsArrivalModeDefOf.CenterDrop);
            if (c == null) return;
            IncidentContext ctx = c.ctx;
            AidOk(MilitaryAid.LastAdjustedPoints < ctx.points, $"adjusted points {MilitaryAid.LastAdjustedPoints:F1} are not below the {ctx.points:F1} paid for");
            AidOk(MilitaryAid.LastArrival == PawnsArrivalModeDefOf.CenterDrop, $"the arrival was {MilitaryAid.LastArrival?.defName}");
            AidLand(map, c.pawns, others);
            AidOk(c.pawns.All(p => p.Spawned), "the pawns did not land");
            AidOk(!other.Destroyed && other.Spawned && other.ticksToImpact == ticks && other.innerContainer.Count == 1 && !other.innerContainer.Any(t => t.Spawned),
                $"a pod that was already in the air was touched: destroyed {other.Destroyed}, spawned {other.Spawned}, {other.ticksToImpact} ticks to impact (was {ticks}), {other.innerContainer.Count} things inside");
            if (!other.Destroyed) other.Destroy();
            var before = new HashSet<int>(WorldParty.All.Select(x => x.ID));
            foreach (Pawn p in c.pawns.ToList())
                if (p.Spawned) p.ExitMap(false, Rot4.Invalid);
            List<WorldParty> bands = NewBands(before, r.T1.Settlement);
            AidOk(bands.Count == 1 && Near(bands[0].strength, ctx.strengthPaid), $"{bands.Count} bands, strength {(bands.Count > 0 ? bands[0].strength.ToString("F2") : "-")}, paid {ctx.strengthPaid:F2}");
        }

        // ---- a3 floor, stale call, vanilla reasons ----

        private static void A3Floor(Map map)
        {
            using AidRig r = AidRig.Make(map);
            if (r == null)
            {
                aidNow.Add("no ally with two towns in reach: " + AidRig.WhyNot);
                return;
            }
            float floor = MilitaryAid.Floor(r.A), low = floor / Tuning.T.aidShare - 10f;
            r.Garrisons(low, 0f);
            DiaOption opt = r.Option();
            AidOk(opt != null && opt.disabled && opt.disabledReason != null && opt.disabledReason.Contains(r.T1.Settlement.Label) && opt.disabledReason.Contains(Mathf.CeilToInt(floor).ToString()),
                $"too weak: option {(opt == null ? "missing" : opt.disabled ? "disabled" : "enabled")}, reason '{opt?.disabledReason}' (T1 {r.T1.Settlement.Label}, floor {Mathf.CeilToInt(floor)})");
            // Built while Ready, clicked after the town was lowered: refused before goodwill is spent.
            r.Garrisons(400f, 0f);
            opt = r.Option();
            if (opt == null || opt.disabled)
            {
                aidNow.Add("no enabled option to go stale");
                return;
            }
            r.T1.garrison = low;
            int goodwill = r.A.PlayerGoodwill, contexts = AidComp.contexts.Count, lords = map.lordManager.lords.Count, refused = MilitaryAid.StatRefused;
            string reason = MilitaryAid.Plan(r.A, map).reason;
            DiaNode next = AidClick(opt);
            AidOk(AidComp.contexts.Count == contexts && map.lordManager.lords.Count == lords, "a stale call made a group");
            AidOk(Near(r.T1.garrison, low), $"a stale call changed the garrison to {r.T1.garrison:F1}");
            AidOk(r.A.PlayerGoodwill == goodwill, $"a stale call spent goodwill ({goodwill} -> {r.A.PlayerGoodwill})");
            AidOk(MilitaryAid.StatRefused == refused + 1, $"StatRefused {refused} -> {MilitaryAid.StatRefused}");
            AidOk(next != null && reason != null && next.text.Resolve() == reason, $"the node after a refusal says '{next?.text.Resolve()}', not '{reason}'");
            // Vanilla's own reason stays where vanilla gave one, though the plan is refused too.
            r.A.lastMilitaryAidRequestTick = Find.TickManager.TicksGame;
            opt = r.Option();
            string wait = "WaitTime".Translate(60000.ToStringTicksToPeriod());
            AidOk(opt != null && opt.disabled && opt.disabledReason == wait, $"on cooldown the reason is '{opt?.disabledReason}', not vanilla's '{wait}'");
        }

        // ---- a4 a tribe walks in, a4b a foreign shape ----

        private static void A4Tribe(Map map)
        {
            using AidRig r = AidRig.Make(map, tribe: true);
            if (r == null)
            {
                AidSkip("no callable tribe with a town in reach: " + AidRig.WhyNot);
                return;
            }
            r.Garrisons(500f);
            MilitaryAid.AidPlan plan = MilitaryAid.Plan(r.A, map);
            AidOk(plan.state == AidState.Ready && plan.onFoot, $"the tribe's plan is {plan.state} on foot {plan.onFoot} ({plan.reason})");
            DiaOption opt = r.Option();
            AidOk(opt != null && !opt.disabled && (opt.link == null || opt.link.text.RawText != FactionDialogMaker.CantMakeItInTime(r.A, r.N).text.RawText), "the tribe's option still says it cannot come in time");
            if (opt == null || opt.disabled) return;
            var before = new HashSet<int>(map.listerThings.AllThings.Select(t => t.thingIDNumber));
            MilitaryAid.LastArrival = null;
            AidCall c = AidMakeCall(r, arrivalDefault: false);
            if (c == null) return;
            AidOk(MilitaryAid.LastArrival == PawnsArrivalModeDefOf.EdgeWalkIn, $"the arrival was {MilitaryAid.LastArrival?.defName}");
            AidOk(c.pawns.Count > 0 && c.pawns.All(p => p.Spawned), "not every pawn walked in");
            AidOk(!map.listerThings.AllThings.Any(t => t is Skyfaller && !before.Contains(t.thingIDNumber)), "a pod came down");
            r.A.lastMilitaryAidRequestTick = -9999999;
            r.MakeAlly();
            r.SetReach(r.d1 - 1f);
            DiaOption far = r.Option();
            AidOk(far != null && far.disabled, "out of reach the option is not disabled");
        }

        private static void A4bForeign(Map map)
        {
            using AidRig r = AidRig.Make(map);
            if (r == null)
            {
                aidNow.Add("no ally with two towns in reach: " + AidRig.WhyNot);
                return;
            }
            r.Garrisons(400f, 0f);
            Action marker = () => { };
            DiaNode odd = new DiaNode("an option no mod here knows");
            var opt = new DiaOption("odd") { action = marker, link = odd };
            MethodInfo postfix = AccessTools.Method(typeof(Patch_FactionDialogMaker_RequestMilitaryAidOption), "Postfix");
            postfix.Invoke(null, new object[] { opt, map, r.A, r.N });
            AidOk(opt.action == marker && opt.link == odd && !opt.disabled && opt.linkLateBind == null, "the option of a foreign shape was changed");
        }

        // ---- a5 the storyteller, a5b one lord ----

        private static IncidentParms StorytellerAid(Map map, Faction f, float points)
        {
            IncidentParms parms = StorytellerUtility.DefaultParmsNow(IncidentDefOf.RaidFriendly.category, map);
            parms.faction = f;
            parms.points = points;
            return parms;
        }

        private static string NewestLetterText(HashSet<Letter> before) =>
            Find.LetterStack.LettersListForReading.Where(l => !before.Contains(l)).OfType<ChoiceLetter>().Select(l => l.Text.Resolve()).LastOrDefault();

        private static void A5Storyteller(Map map)
        {
            using AidRig r = AidRig.Make(map);
            if (r == null)
            {
                aidNow.Add("no ally with two towns in reach (and vanilla's filter taking it)");
                return;
            }
            r.Garrisons(3000f, 0f);
            IncidentWorker worker = IncidentDefOf.RaidFriendly.Worker;
            IncidentParms parms = StorytellerAid(map, null, 400f);
            var ours = worker as IncidentWorker_RaidFriendly_LW;
            AidOk(ours != null && ours.FactionCanBeGroupSource(r.A, parms), "the filter does not take a Ready ally");
            r.SetReach(r.d1 - 1f);
            AidOk(ours != null && !ours.FactionCanBeGroupSource(r.A, parms), "the filter takes an ally with no town in reach");
            r.SetReach((r.d1 + r.d2) / 2f);
            MilitaryAid.TestArrival = PawnsArrivalModeDefOf.EdgeWalkIn;
            float sendable = MilitaryAid.Sendable(r.T1, AidComp.ExistingStateFor(r.A));
            var letters = new HashSet<Letter>(Find.LetterStack.LettersListForReading);
            int mark = AidComp.contexts.Count;
            bool ok = worker.TryExecute(StorytellerAid(map, r.A, 400f));
            IncidentContext ctx = AidComp.contexts.Skip(mark).FirstOrDefault(c => c.kind == ContextKind.Aid);
            AidOk(ok && ctx != null, $"the storyteller's aid did not come ({ok}, context {ctx != null})");
            if (ctx == null) return;
            AidOk(ctx.originId == r.T1.Settlement.ID && Near(ctx.points, Mathf.Min(400f, sendable)) && ctx.callerId == -1, $"origin {ctx.originId}, points {ctx.points:F1}, want {Mathf.Min(400f, sendable):F1}, caller {ctx.callerId}");
            string letter = NewestLetterText(letters);
            AidOk(letter != null && letter.Contains(r.T1.Settlement.Label), $"the letter does not name {r.T1.Settlement.Label}: '{letter}'");
        }

        private static void A5bOneLord(Map map)
        {
            using AidRig r = AidRig.Make(map);
            if (r == null)
            {
                aidNow.Add("no ally with two towns in reach: " + AidRig.WhyNot);
                return;
            }
            r.Garrisons(3000f, 0f);
            MilitaryAid.TestArrival = PawnsArrivalModeDefOf.EdgeWalkInGroups;
            int lords = map.lordManager.lords.Count, mark = AidComp.contexts.Count;
            bool ok = IncidentDefOf.RaidFriendly.Worker.TryExecute(StorytellerAid(map, r.A, 1000f));
            var made = AidComp.contexts.Skip(mark).Where(c => c.kind == ContextKind.Aid).ToList();
            AidOk(ok && MilitaryAid.LastGroups >= 2, $"the arrival made {MilitaryAid.LastGroups} groups ({ok})");
            AidOk(map.lordManager.lords.Count == lords + 1 && made.Count == 1, $"{map.lordManager.lords.Count - lords} new lords, {made.Count} contexts");
            if (made.Count == 1) AidOk(Near(made[0].strengthPaid, made[0].points) && made[0].strengthPaid > 0f, $"paid {made[0].strengthPaid:F1} of {made[0].points:F1}");
        }

        // ---- a6 permits and quests ----

        private static void A6Permits(Map map)
        {
            using AidRig r = AidRig.Make(map);
            if (r == null)
            {
                aidNow.Add("no ally with two towns in reach: " + AidRig.WhyNot);
                return;
            }
            r.Garrisons(3000f, 0f);
            IntVec3 cell = CellFinder.RandomClosewalkCellNear(map.Center, map, 10);
            var shapes = new (string name, IncidentParms parms)[]
            {
                ("permit", new IncidentParms { target = map, faction = r.A, raidArrivalModeForQuickMilitaryAid = true, spawnCenter = cell, points = 500f, silent = true }),
                ("spawn centre", new IncidentParms { target = map, faction = r.A, spawnCenter = cell, points = 500f, silent = true }),
                ("quest", new IncidentParms { target = map, faction = r.A, quest = Quest.MakeRaw(), points = 500f, silent = true }),
            };
            foreach ((string name, IncidentParms parms) in shapes)
            {
                int contexts = AidComp.contexts.Count;
                float garrison = r.T1.garrison;
                IncidentDefOf.RaidFriendly.Worker.TryExecute(parms);
                AidOk(AidComp.contexts.Count == contexts && Near(r.T1.garrison, garrison), $"{name}-shaped parms made {AidComp.contexts.Count - contexts} contexts, garrison {garrison:F1} -> {r.T1.garrison:F1}");
            }
        }

        // ---- a11 the cap after vanilla's scaling, the floor, a call that made no group ----

        private static readonly MethodInfo MemberwiseCloneMethod = typeof(object).GetMethod("MemberwiseClone", BindingFlags.Instance | BindingFlags.NonPublic);

        /// <summary>An arrival as <paramref name="from"/> is, with its points scaled by <paramref name="factor"/>: vanilla's own scaling can go above 1 (a layer, a mod's arrival).</summary>
        private static PawnsArrivalModeDef ScaledArrival(PawnsArrivalModeDef from, float factor)
        {
            _ = from.Worker; // made before the copy, so the copy shares it
            var copy = (PawnsArrivalModeDef)MemberwiseCloneMethod.Invoke(from, null);
            copy.pointsFactorCurve = new SimpleCurve { new CurvePoint(0f, factor), new CurvePoint(1000000f, factor) };
            return copy;
        }

        /// <summary>The garrison at which T1 can send exactly <paramref name="sendable"/> points (its share, or what its reserve leaves, whichever is less).</summary>
        private static float GarrisonFor(AidRig r, float sendable)
        {
            r.Garrisons(1f, 0f); // the population the target garrison is read from
            float reserve = Tuning.T.aidReserve * SettlementEconomy.TargetGarrison(r.T1, AidComp.ExistingStateFor(r.A));
            return Mathf.Max(sendable / Tuning.T.aidShare, sendable + reserve);
        }

        private static void A11Cap(Map map)
        {
            using AidRig r = AidRig.Make(map);
            if (r == null)
            {
                aidNow.Add("no ally with two towns in reach: " + AidRig.WhyNot);
                return;
            }
            Tuning.T.aidMinPoints = 1f; // the tuned minimum is not what these look at: the faction's own is
            float min = RaidStrategyDefOf.ImmediateAttackFriendly.Worker.MinimumPoints(r.A, PawnGroupKindDefOf.Combat), floor = MilitaryAid.Floor(r.A);
            AidOk(min > 0f && floor >= min * 1.05f - 0.01f, $"the floor {floor:F1} is below what vanilla generates for ({min:F1} x 1.05)");
            // Between the faction's minimum and vanilla's 1.05 times it: vanilla would generate for more than the town pays, so the town cannot answer.
            r.Garrisons(GarrisonFor(r, min * 1.02f), 0f);
            AidOk(Near(MilitaryAid.Sendable(r.T1, AidComp.ExistingStateFor(r.A)), min * 1.02f, 0.5f), "the garrison does not give the sendable the case asks for");
            MilitaryAid.AidPlan weak = MilitaryAid.Plan(r.A, map);
            AidOk(weak.state == AidState.Refused, $"a town that can send {min * 1.02f:F1} (minimum {min:F1}, floor {floor:F1}) is {weak.state}");
            // At the floor, with an arrival that scales up: the group is made for what the town pays, not more.
            r.Garrisons(GarrisonFor(r, floor + 1f), 0f);
            AidCall c = AidMakeCall(r, ScaledArrival(PawnsArrivalModeDefOf.EdgeWalkIn, 1.5f));
            if (c != null)
            {
                AidOk(c.pawns.Count > 0, "no pawn came");
                AidOk(MilitaryAid.LastAdjustedPoints <= c.ctx.points + 0.01f && MilitaryAid.LastAdjustedPoints >= min, $"generated for {MilitaryAid.LastAdjustedPoints:F1} points, the town pays {c.ctx.points:F1}");
            }
            // The same with a town that has far more to send than vanilla's scaling adds.
            r.A.lastMilitaryAidRequestTick = -9999999;
            r.MakeAlly();
            r.Garrisons(3000f, 0f);
            AidCall big = AidMakeCall(r, ScaledArrival(PawnsArrivalModeDefOf.EdgeWalkIn, 1.5f));
            if (big != null) AidOk(Near(MilitaryAid.LastAdjustedPoints, big.ctx.points, 0.05f) && big.ctx.points > floor, $"generated for {MilitaryAid.LastAdjustedPoints:F1} points, the town pays {big.ctx.points:F1} (floor {floor:F1})");
            // The storyteller's request below the floor: the town pays what the smallest group costs, not the request.
            r.Garrisons(3000f, 0f);
            MilitaryAid.TestArrival = PawnsArrivalModeDefOf.EdgeWalkIn;
            int mark = AidComp.contexts.Count;
            bool ok = IncidentDefOf.RaidFriendly.Worker.TryExecute(StorytellerAid(map, r.A, 1f));
            IncidentContext low = AidComp.contexts.Skip(mark).FirstOrDefault(x => x.kind == ContextKind.Aid);
            AidOk(ok && low != null && Near(low.points, floor, 0.05f) && MilitaryAid.LastAdjustedPoints <= low.points + 0.01f, $"a request of 1 point: {(low == null ? "no group" : low.points.ToString("F1") + " paid")}, floor {floor:F1}, generated for {MilitaryAid.LastAdjustedPoints:F1}");
            // A call that made no group to account for charges nothing.
            r.Garrisons(400f, 0f);
            MilitaryAid.AidPlan plan = MilitaryAid.Plan(r.A, map);
            float garrison = r.T1.garrison;
            int sourced = MilitaryAid.StatSourced;
            if (plan.state == AidState.Ready)
            {
                MilitaryAid.Notify_Sent(plan, 100f, new List<IncidentContext>());
                AidOk(Near(r.T1.garrison, garrison) && MilitaryAid.StatSourced == sourced, $"a call with no group charged the town ({garrison:F1} -> {r.T1.garrison:F1})");
            }
            else aidNow.Add($"the plan for the empty call is {plan.state}");
        }

        // ---- a12 the cap belongs to the call being executed, a13 the counters of a half ----

        /// <summary>A walk-in arrival that runs <see cref="Hook"/> where the worker resolves the spawn center: inside the call's scope, before vanilla adjusts the points.</summary>
        public class PawnsArrivalModeWorker_AidProbe : PawnsArrivalModeWorker_EdgeWalkIn
        {
            internal static Action Hook;

            // Declared (not just inherited) so frameworks that patch Arrive on every arrival-mode worker type, such as Vanilla
            // Expanded Framework's raid patches, find a method on this type instead of logging "Error patching" at startup.
            public override void Arrive(List<Pawn> pawns, IncidentParms parms) => base.Arrive(pawns, parms);

            public override bool TryResolveRaidSpawnCenter(IncidentParms parms)
            {
                Hook?.Invoke();
                return base.TryResolveRaidSpawnCenter(parms);
            }
        }

        private static readonly FieldInfo ArrivalWorkerField = AccessTools.Field(typeof(PawnsArrivalModeDef), "workerInt");

        private static void A12CapScope(Map map)
        {
            using AidRig r = AidRig.Make(map);
            if (r == null)
            {
                aidNow.Add("no ally with two towns in reach: " + AidRig.WhyNot);
                return;
            }
            Tuning.T.aidMinPoints = 1f;
            Faction other = Find.FactionManager.AllFactionsListForReading.FirstOrDefault(f => f != r.A && !f.IsPlayer && !f.Hidden && f.def.humanlikeFaction && f.HostileTo(Faction.OfPlayer));
            if (other == null)
            {
                aidSkipNow = "no hostile faction besides the ally";
                return;
            }
            PawnsArrivalModeDef probe = ScaledArrival(PawnsArrivalModeDefOf.EdgeWalkIn, 1.5f);
            probe.workerClass = typeof(PawnsArrivalModeWorker_AidProbe);
            ArrivalWorkerField.SetValue(probe, null);
            const float Raw = 900f;
            float vanillaHostile = IncidentWorker_Raid.AdjustedRaidPoints(Raw, probe, RaidStrategyDefOf.ImmediateAttack, other, PawnGroupKindDefOf.Combat, map);
            float vanillaOwnFaction = IncidentWorker_Raid.AdjustedRaidPoints(Raw, probe, RaidStrategyDefOf.ImmediateAttack, r.A, PawnGroupKindDefOf.Combat, map);
            r.Garrisons(GarrisonFor(r, MilitaryAid.Floor(r.A) + 1f), 0f);
            float vanillaFriendly = IncidentWorker_Raid.AdjustedRaidPoints(Raw, probe, RaidStrategyDefOf.ImmediateAttackFriendly, r.A, PawnGroupKindDefOf.Combat, map);
            float? hostile = null, ownFaction = null, excludedPoints = null, generatedOnly = null;
            bool excludedRan = false;
            int excludedAid = -1;
            IncidentContext templateBefore = null, templateAfter = null;
            PawnsArrivalModeWorker_AidProbe.Hook = () =>
            {
                PawnsArrivalModeWorker_AidProbe.Hook = null; // the incidents below arrive the same way: the probe runs once
                // Inside the aid call: another faction's raid on the same map, and the ally's own faction with a raid's strategy (not the call's).
                hostile = IncidentWorker_Raid.AdjustedRaidPoints(Raw, probe, RaidStrategyDefOf.ImmediateAttack, other, PawnGroupKindDefOf.Combat, map);
                ownFaction = IncidentWorker_Raid.AdjustedRaidPoints(Raw, probe, RaidStrategyDefOf.ImmediateAttack, r.A, PawnGroupKindDefOf.Combat, map);
                // A friendly incident that is not the call's (forced, so not the storyteller's) with the call's faction, map, strategy and arrival, executed and generated here.
                templateBefore = Bridge.Scope;
                int contexts = AidComp.contexts.Count;
                var excluded = new IncidentParms { target = map, faction = r.A, points = Raw, forced = true, raidStrategy = RaidStrategyDefOf.ImmediateAttackFriendly, raidArrivalMode = probe };
                excludedRan = IncidentDefOf.RaidFriendly.Worker.TryExecute(excluded);
                excludedPoints = excluded.points;
                excludedAid = AidComp.contexts.Skip(contexts).Count(c => c.kind == ContextKind.Aid);
                // The same without TryExecute (a generation alone, nothing spawned): only the parms being generated say whose adjustment it is.
                var only = new IncidentParms { target = map, faction = r.A, points = Raw, forced = true, raidStrategy = RaidStrategyDefOf.ImmediateAttackFriendly, raidArrivalMode = probe };
                Faction lastRaid = map.StoryState.lastRaidFaction;
                if (((IncidentWorker_Raid)IncidentDefOf.RaidFriendly.Worker).TryGenerateRaidInfo(only, out List<Pawn> unspawned, debugTest: true))
                {
                    generatedOnly = only.points;
                    foreach (Pawn pawn in unspawned) Find.WorldPawns.PassToWorld(pawn, PawnDiscardDecideMode.Discard);
                }
                map.StoryState.lastRaidFaction = lastRaid;
                templateAfter = Bridge.Scope;
            };
            AidCall c;
            try
            {
                c = AidMakeCall(r, probe);
            }
            finally
            {
                PawnsArrivalModeWorker_AidProbe.Hook = null;
            }
            if (c == null) return;
            AidOk(hostile.HasValue && ownFaction.HasValue, "the probe did not run inside the call (the case proves nothing)");
            if (hostile.HasValue && ownFaction.HasValue)
            {
                AidOk(vanillaHostile > c.ctx.points + 1f && vanillaOwnFaction > c.ctx.points + 1f, $"vanilla adjusts {Raw:F0} to {vanillaHostile:F1}/{vanillaOwnFaction:F1}, not above what the town pays {c.ctx.points:F1} (the case proves nothing)");
                AidOk(Near(hostile.Value, vanillaHostile, 0.01f), $"another faction's raid adjusted inside the aid call: {hostile.Value:F1}, vanilla {vanillaHostile:F1}");
                AidOk(Near(ownFaction.Value, vanillaOwnFaction, 0.01f), $"the ally's raid-strategy adjustment inside the aid call: {ownFaction.Value:F1}, vanilla {vanillaOwnFaction:F1}");
            }
            AidOk(excludedRan && excludedPoints.HasValue && generatedOnly.HasValue, $"the excluded incidents did not run inside the call (the case proves nothing): executed {excludedRan}, generated {generatedOnly.HasValue}");
            if (excludedPoints.HasValue && generatedOnly.HasValue)
            {
                AidOk(vanillaFriendly > c.ctx.points + 1f, $"vanilla adjusts {Raw:F0} friendly to {vanillaFriendly:F1}, not above what the town pays {c.ctx.points:F1} (the case proves nothing)");
                AidOk(Near(excludedPoints.Value, vanillaFriendly, 0.01f), $"an excluded friendly incident with the call's faction, map, strategy and arrival: {excludedPoints.Value:F1}, vanilla {vanillaFriendly:F1}");
                AidOk(Near(generatedOnly.Value, vanillaFriendly, 0.01f), $"a generation with the call's faction, map, strategy and arrival that is not the call's: {generatedOnly.Value:F1}, vanilla {vanillaFriendly:F1}");
            }
            AidOk(excludedAid == 0, $"an excluded incident inside the call made {excludedAid} aid contexts");
            AidOk(templateBefore != null && templateBefore.kind == ContextKind.Aid && ReferenceEquals(templateBefore, templateAfter), "the call's own context template is not back after the excluded incidents");
            AidOk(Bridge.Scope == null, "a context template is left after the call");
            // The call's own adjustment is capped all the same.
            AidOk(MilitaryAid.LastAdjustedPoints <= c.ctx.points + 0.01f && MilitaryAid.LastAdjustedPoints > 0f, $"generated for {MilitaryAid.LastAdjustedPoints:F1} points, the town pays {c.ctx.points:F1}");
            // A call inside a call: the outer scope is back when the inner one ends, and each owns only its own parms.
            var plan = new MilitaryAid.AidPlan { state = AidState.Ready, source = r.T1.Settlement, life = r.T1 };
            var outerParms = new IncidentParms { target = map, faction = r.A };
            var innerParms = new IncidentParms { target = map, faction = r.A };
            MilitaryAid.AidScope outer = MilitaryAid.Stash(plan, 10f, outerParms);
            try
            {
                MilitaryAid.AidScope inner = MilitaryAid.Stash(plan, 20f, innerParms);
                AidOk(MilitaryAid.Owns(innerParms) && !MilitaryAid.Owns(outerParms), "inside the inner call the outer one's parms are owned, or the inner's are not");
                MilitaryAid.Unstash(inner);
                AidOk(MilitaryAid.Owns(outerParms) && !MilitaryAid.Owns(innerParms), "after the inner call the outer one's scope is not back");
            }
            finally
            {
                MilitaryAid.Unstash(outer);
            }
            AidOk(!MilitaryAid.Owns(outerParms), "a scope is left after the outer call");
            A12Nested(r, map, probe);
        }

        /// <summary>A sourced call inside a sourced call (a callback runs a second aid incident): each is debited, each lord is accounted to its own call, and the outer one allocates nothing of the inner one's.</summary>
        private static void A12Nested(AidRig r, Map map, PawnsArrivalModeDef probe)
        {
            float floor = MilitaryAid.Floor(r.A), outerRequest = Mathf.Max(400f, floor * 3f), innerRequest = floor * 1.5f;
            r.Garrisons(GarrisonFor(r, outerRequest * 2f), 0f);
            float before = r.T1.garrison, sendable = MilitaryAid.Sendable(r.T1, AidComp.ExistingStateFor(r.A));
            float wantOuter = Mathf.Min(Mathf.Max(outerRequest, floor), sendable), wantInner = Mathf.Min(Mathf.Max(innerRequest, floor), sendable);
            AidOk(wantOuter > wantInner + 1f && before > wantOuter + wantInner, $"the nesting case has no room (outer {wantOuter:F1}, inner {wantInner:F1}, garrison {before:F1}): it proves nothing");
            var outerParms = StorytellerAid(map, r.A, outerRequest);
            var innerParms = StorytellerAid(map, r.A, innerRequest);
            bool innerOk = false, ran = false;
            MilitaryAid.TestArrival = probe;
            PawnsArrivalModeWorker_AidProbe.Hook = () =>
            {
                PawnsArrivalModeWorker_AidProbe.Hook = null;
                ran = true;
                innerOk = IncidentDefOf.RaidFriendly.Worker.TryExecute(innerParms);
            };
            int mark = AidComp.contexts.Count;
            bool outerOk;
            try
            {
                outerOk = IncidentDefOf.RaidFriendly.Worker.TryExecute(outerParms);
            }
            finally
            {
                PawnsArrivalModeWorker_AidProbe.Hook = null;
            }
            AidOk(ran && outerOk && innerOk, $"the nested call did not run (hook {ran}, outer {outerOk}, inner {innerOk})");
            List<IncidentContext> made = AidComp.contexts.Skip(mark).Where(c => c.kind == ContextKind.Aid).OrderBy(c => c.points).ToList();
            AidOk(made.Count == 2, $"two sourced calls made {made.Count} aid contexts");
            if (made.Count != 2) return;
            IncidentContext inner = made[0], outer = made[1];
            AidOk(inner.aidCall != 0 && outer.aidCall != 0 && inner.aidCall != outer.aidCall, $"the contexts carry calls {inner.aidCall} and {outer.aidCall}");
            AidOk(Near(outer.points, wantOuter) && Near(inner.points, wantInner), $"the calls paid {outer.points:F1} and {inner.points:F1}, want {wantOuter:F1} and {wantInner:F1}");
            AidOk(Near(before - r.T1.garrison, wantOuter + wantInner), $"the town was debited {before - r.T1.garrison:F1} for two calls of {wantOuter:F1} and {wantInner:F1}");
            AidOk(Near(outer.strengthPaid, wantOuter) && Near(inner.strengthPaid, wantInner), $"the lords carry {outer.strengthPaid:F1} and {inner.strengthPaid:F1}, want {wantOuter:F1} and {wantInner:F1}");
            AidOk(outerParms.points <= wantOuter + 0.01f && innerParms.points <= wantInner + 0.01f && innerParms.points > 0f, $"generated for {outerParms.points:F1} and {innerParms.points:F1} points, paid {wantOuter:F1} and {wantInner:F1}");
            float total = 0f;
            foreach (IncidentContext ctx in made)
            {
                Lord lord = map.lordManager.lords.FirstOrDefault(l => l.loadID == ctx.lordId);
                AidOk(lord != null && Near(ctx.generatedPower, PowerOf(lord.ownedPawns)), $"the context of call {ctx.aidCall} has {ctx.generatedPower:F1} power, its own lord {(lord == null ? "is gone" : PowerOf(lord.ownedPawns).ToString("F1"))}");
                ctx.exitedPower = ctx.generatedPower; // everyone comes home
                total += MilitaryAid.ReturnStrength(ctx);
            }
            AidOk(Near(total, wantOuter + wantInner), $"the survivors of two calls bring home {total:F1}, the town paid {wantOuter + wantInner:F1}");
            AidOk(Bridge.Scope == null, "a context template is left after the nested calls");
        }

        /// <summary>
        /// The counters of a reload fixture's half (<see cref="CloseCounters"/>): a fixture's dispatch, return or delivery shows to the comparison and goes, and what the
        /// world made before the half started stays, so a world that dispatched nothing still fails its gate.
        /// </summary>
        private static void A13CounterScope()
        {
            BridgeStats run = BridgeStats.Take();
            int merchants = Bridge.StatMerchants, returns = Bridge.StatReturns, delivered = Bridge.StatTradesArrived;
            try
            {
                var moves = new (string name, Action move)[]
                {
                    ("war bands", () => Bridge.StatWarBands++), ("raids arrived", () => Bridge.StatRaidsArrived++), ("retries", () => Bridge.StatRaidRetries++),
                    ("no way in", () => Bridge.StatRaidNoWayIn++), ("no pawns", () => Bridge.StatRaidNoPawns++), ("turned back", () => Bridge.StatWarBandsTurnedBack++),
                    ("merchants", () => Bridge.StatMerchants++), ("trades arrived", () => Bridge.StatTradesArrived++), ("returns", () => Bridge.StatReturns++),
                    ("turn-back messages", () => Bridge.StatTurnBackMessages["a13"] = 1),
                };
                foreach ((string name, Action move) in moves)
                {
                    BridgeStats half = BridgeStats.Take();
                    move();
                    AidOk(!BridgeStats.Take().Same(half), $"the comparison does not see a fixture's {name}");
                    var problems = new List<string>();
                    CloseCounters(half, problems, "a13");
                    AidOk(problems.Count == 0 && BridgeStats.Take().Same(half), $"{name} is not back after the half: {string.Join("; ", problems)}");
                }
                // A dispatch, a return and a delivery of the world before the half stay; the fixture's go.
                Bridge.StatMerchants++;
                Bridge.StatReturns++;
                Bridge.StatTradesArrived++;
                BridgeStats start = BridgeStats.Take();
                Bridge.StatMerchants += 2;
                Bridge.StatReturns += 3;
                Bridge.StatTradesArrived += 4;
                CloseCounters(start, new List<string>(), "a13");
                AidOk(Bridge.StatMerchants == merchants + 1 && Bridge.StatReturns == returns + 1 && Bridge.StatTradesArrived == delivered + 1,
                    $"after the half: merchants {Bridge.StatMerchants - merchants}, returns {Bridge.StatReturns - returns}, deliveries {Bridge.StatTradesArrived - delivered} more than before (the world's one each)");
            }
            finally
            {
                run.Restore();
            }
        }

        // ---- a7 off and the random stream ----

        private static readonly FieldInfo RandSeed = typeof(Rand).GetField("seed", BindingFlags.NonPublic | BindingFlags.Static);
        private static readonly FieldInfo RandIterations = typeof(Rand).GetField("iterations", BindingFlags.NonPublic | BindingFlags.Static);

        private static (uint seed, uint iterations) RandState() => ((uint)RandSeed.GetValue(null), (uint)RandIterations.GetValue(null));

        private static void A7OffAndRng(Map map)
        {
            // The setting off: vanilla's option, vanilla's click, vanilla's filter.
            using (AidRig b = AidRig.Make(map, tribe: true))
            {
                if (b == null) AidSkip("setting off: no callable tribe: " + AidRig.WhyNot);
                else
                {
                    b.Garrisons(500f);
                    LivingWorldMod.Settings.aidFromTowns = false;
                    DiaOption opt = b.Option();
                    AidOk(opt != null && !opt.disabled && opt.link != null && opt.link.text.RawText == FactionDialogMaker.CantMakeItInTime(b.A, b.N).text.RawText, "with the setting off the tribe's option is not vanilla's");
                }
            }
            using AidRig r = AidRig.Make(map, comms: true);
            if (r == null)
            {
                AidSkip("no callable ally with two towns in reach: " + AidRig.WhyNot);
                return;
            }
            r.Garrisons(400f, 0f);
            LivingWorldMod.Settings.aidFromTowns = false;
            CheckVanillaAidCall(r, "with the setting off");
            r.SetReach(r.d1 - 1f);
            IncidentParms parms = StorytellerAid(map, null, 400f);
            var vanilla = new IncidentWorker_RaidFriendly { def = IncidentDefOf.RaidFriendly };
            bool want = vanilla.FactionCanBeGroupSource(r.A, parms);
            AidOk(want, "vanilla's filter refuses the fixture ally (the case proves nothing)");
            AidOk((IncidentDefOf.RaidFriendly.Worker as IncidentWorker_RaidFriendly_LW)?.FactionCanBeGroupSource(r.A, parms) == want, "with the setting off the filter is not vanilla's");
            LivingWorldMod.Settings.aidFromTowns = true;
            // On, and an ally the plan has nothing to say about (no state of its own: vanilla's way): the filter is vanilla's, not a refusal.
            var states = (Dictionary<int, FactionState>)AccessTools.Field(typeof(LivingWorldComponent), "stateById").GetValue(AidComp);
            FactionState state = states[r.A.loadID];
            states.Remove(r.A.loadID);
            try
            {
                AidOk(MilitaryAid.Plan(r.A, map).state == AidState.NotApplicable, "an ally without a state of its own has a plan other than NotApplicable (the case proves nothing)");
                AidOk((IncidentDefOf.RaidFriendly.Worker as IncidentWorker_RaidFriendly_LW)?.FactionCanBeGroupSource(r.A, parms) == want, "with the setting on, the filter refuses an ally the plan does not apply to");
            }
            finally
            {
                states[r.A.loadID] = state;
            }
            // The random stream: planning and building the option draw nothing; the pick does not depend on the stream around it.
            r.SetReach(r.d2 + 1f);
            // Equal weights, so an unseeded pick would land on each town about half the time.
            float w1 = (400f + 50f) / Mathf.Pow(r.d1 + 5f, 2f);
            r.Garrisons(400f, w1 * Mathf.Pow(r.d2 + 5f, 2f) - 50f);
            (uint seed, uint iterations) = RandState();
            MilitaryAid.AidPlan first = MilitaryAid.Plan(r.A, map);
            AidOk(RandState() == (seed, iterations), "planning moved the random stream");
            AidOk(first.state == AidState.Ready, $"the plan with both towns in reach is {first.state}");
            (seed, iterations) = RandState();
            r.Option();
            AidOk(RandState() == (seed, iterations), "building the option moved the random stream");
            var picks = new HashSet<Settlement>();
            for (int outer = 1; outer <= 12; outer++)
            {
                Rand.PushState(outer * 7919);
                picks.Add(MilitaryAid.Plan(r.A, map).source);
                Rand.PopState();
            }
            AidOk(picks.Count == 1, $"the pick changed with the stream around it ({picks.Count} different towns in 12 tries)");
        }

        // ---- a8 saved fields ----

        private static void A8Saved()
        {
            if (Scribe.mode != LoadSaveMode.Inactive)
            {
                AidSkip("a Scribe session is open");
                return;
            }
            string dir = Path.Combine(Path.GetTempPath(), "lw-aid-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                string written = Path.Combine(dir, "written.xml"), visit = Path.Combine(dir, "visit.xml");
                var ctx = new IncidentContext { id = 7, kind = ContextKind.Aid, callerId = 42, strengthPaid = 12.5f };
                Scribe.saver.InitSaving(written, "Block");
                try
                {
                    Scribe_Deep.Look(ref ctx, "ctx");
                }
                finally
                {
                    Scribe.saver.FinalizeSaving();
                }
                string text = File.ReadAllText(written);
                AidOk(text.Contains("<kind>Aid</kind>") && text.Contains("<caller>42</caller>"), "the file has no <kind>Aid</kind> and <caller>42</caller>");
                IncidentContext back = ReadContext(written);
                AidOk(back != null && back.kind == ContextKind.Aid && back.callerId == 42 && Near(back.strengthPaid, 12.5f), $"read back kind {back?.kind}, caller {back?.callerId}");
                File.WriteAllText(visit, "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n<Block><ctx><id>3</id><kind>Visit</kind></ctx></Block>");
                IncidentContext old = ReadContext(visit);
                AidOk(old != null && old.kind == ContextKind.Visit && old.callerId == -1, $"a body without a caller reads {old?.callerId}");
            }
            finally
            {
                try
                {
                    Directory.Delete(dir, recursive: true);
                }
                catch (IOException)
                {
                }
            }
        }

        private static IncidentContext ReadContext(string file)
        {
            IncidentContext ctx = null;
            Scribe.loader.InitLoading(file);
            try
            {
                Scribe_Deep.Look(ref ctx, "ctx");
            }
            finally
            {
                Scribe.loader.FinalizeLoading();
            }
            return ctx;
        }

        // ---- a9 across the reload ----

        private sealed class AidAcross
        {
            public AidRig rig;
            public AidMark mark;
            public List<string> problems;
            public int lordId, ctxId, callerId, t1Id, exited;
            public float strengthPaid, generatedPower, exitedPower, garrison;
            public HashSet<int> fixturePawns, rosterBefore;
        }

        private static AidAcross aidAcross;
        private static int aidStageMode;
        private static Lord aidStagedLord;
        private static int aidFixtureLordId = -1;
        private static readonly List<int> aidStagedPawns = new List<int>();

        /// <summary>The bridge's visit counters: staging's visit lord is counted by the bridge and later cases read these
        /// counters as the run's own, so the fixture takes them before the stage and puts them back on every exit.</summary>
        private readonly struct AidVisitStatics
        {
            public readonly int lords, visitors, arrivals, returns;

            private AidVisitStatics(int lords, int visitors, int arrivals, int returns)
            {
                this.lords = lords;
                this.visitors = visitors;
                this.arrivals = arrivals;
                this.returns = returns;
            }

            public static AidVisitStatics Take() =>
                new AidVisitStatics(Bridge.StatVisitLords, Bridge.StatVisitors, Bridge.StatVisitsArrived, Bridge.StatReturns);

            public void Restore()
            {
                Bridge.StatVisitLords = lords;
                Bridge.StatVisitors = visitors;
                Bridge.StatVisitsArrived = arrivals;
                Bridge.StatReturns = returns;
            }
        }

        /// <summary>Test-only stage of the usual blocker (LIVINGWORLD_AID_A9_STAGE=1 a visitor the case clears, =2 one it must leave):
        /// a visit lord of a faction made hostile to the ally, with a town on the layer so the visit is attributed a context.</summary>
        private static bool AidStageHostileVisitor(Map map, AidRig r)
        {
            string stage = Environment.GetEnvironmentVariable("LIVINGWORLD_AID_A9_STAGE");
            aidStageMode = stage == "1" ? 1 : stage == "2" ? 2 : 0;
            aidStagedLord = null;
            aidStagedPawns.Clear();
            aidFixtureLordId = -1;
            if (aidStageMode == 0) return true;
            Faction x = Find.FactionManager.AllFactionsListForReading
                .Where(f => f != r.A && f != Faction.OfPlayer && f != Faction.OfEmpire && !f.defeated && !f.Hidden && !f.def.permanentEnemy
                    && FactionState.IsSimulated(f) && f.def.humanlikeFaction && !f.HostileTo(Faction.OfPlayer)
                    && Find.WorldObjects.Settlements.Any(s => s != null && s.Faction == f && Territory.LayerOf(s.Tile) == Territory.LayerOf(map.Tile)))
                .OrderBy(f => f.loadID)
                .FirstOrDefault();
            if (x == null)
            {
                AidSkip("no faction to stage the hostile visitor with");
                return false;
            }
            r.SetRelation(x, r.A, -80, FactionRelationKind.Hostile);
            bool figures = LivingWorldMod.Settings.figures, fresh = Patch_PawnGenerator_FreshUnrelated.On;
            LivingWorldMod.Settings.figures = false;
            if (!fresh) Patch_PawnGenerator_FreshUnrelated.Enable();
            try
            {
                Pawn pawn = TestPeople.New(x.RandomPawnKind(), x);
                GenSpawn.Spawn(pawn, CellFinder.RandomClosewalkCellNear(map.Center, map, 8), map);
                Lord lord;
                if (aidStageMode == 1)
                {
                    Pawn leaver = TestPeople.New(x.RandomPawnKind(), x);
                    GenSpawn.Spawn(leaver, CellFinder.RandomClosewalkCellNear(map.Center, map, 8), map);
                    lord = LordMaker.MakeNewLord(x, new LordJob_VisitColony(x, map.Center, 60000), map, new List<Pawn> { pawn, leaver });
                    leaver.ExitMap(false, Rot4.Invalid); // a gone visitor gives the settle path work, so a surviving context leaks visibly
                    aidStagedPawns.Add(leaver.thingIDNumber);
                    aidFixtureLordId = lord.loadID;
                }
                else
                {
                    lord = LordMaker.MakeNewLord(x, new LordJob_VisitColony(x, map.Center, 60000), map, new List<Pawn> { pawn });
                }
                aidStagedPawns.Add(pawn.thingIDNumber);
                aidStagedLord = lord;
                return true;
            }
            catch (Exception e)
            {
                AidSkip("staging the hostile visitor threw " + e.Message);
                return false;
            }
            finally
            {
                LivingWorldMod.Settings.figures = figures;
                if (!fresh) Patch_PawnGenerator_FreshUnrelated.Disable();
            }
        }

        /// <summary>Set aside every potential visitor blocker for an unscoped probe.</summary>
        private static void AidSetAsideHostileLords(Map map, List<(Lord lord, int index)> setAside) =>
            AidSetAsideHostileLords(map, null, null, setAside);

        /// <summary>Set aside blockers for the ally, keeping the staged fixture (or stage 2's refused lord).
        /// The lord and its pawns are not cleaned up.</summary>
        private static void AidSetAsideHostileLords(Map map, Faction ally, Lord staged, List<(Lord lord, int index)> setAside)
        {
            if (map == null) return;
            Faction colony = map.ParentFaction ?? Faction.OfPlayer;
            foreach (Lord l in map.lordManager.lords.ToList())
            {
                if (l == staged || l.faction == null || l.faction == colony || !l.AnyActivePawn) continue;
                LordJob job = l.LordJob;
                if (job != null && (!job.CanBlockHostileVisitors || job is LordJob_VoluntarilyJoinable)) continue;
                if (ally != null && (l.faction == ally || !l.faction.HostileTo(ally) || l.faction.HostileTo(colony))) continue;
                int index = map.lordManager.lords.IndexOf(l);
                map.lordManager.lords.RemoveAt(index);
                setAside.Add((l, index));
            }
        }

        /// <summary>Put set-aside lords back at their old positions; a case that left one without its people is a failure.</summary>
        private static void AidRestoreLords(Map map, List<(Lord lord, int index)> setAside, Action<string> report)
        {
            if (map == null) return;
            for (int i = setAside.Count - 1; i >= 0; i--)
            {
                var entry = setAside[i];
                Lord lord = entry.lord;
                int index = entry.index;
                if (lord.ownedPawns.Count == 0) report?.Invoke("the case took the people of a lord that was set aside");
                if (map.lordManager.lords.Contains(lord)) continue;
                int at = index < map.lordManager.lords.Count ? index : map.lordManager.lords.Count;
                map.lordManager.lords.Insert(at, lord);
            }
        }

        /// <summary>The lords that disable the ally's option (AnyBlockingHostileLord): the case's staged lord goes contexts-first
        /// so the hook writes nothing; a lord that is not the fixture refuses the clear untouched. False when a blocker is left.</summary>
        private static bool AidClearHostileLords(Map map, Faction ally)
        {
            Faction colony = map.ParentFaction ?? Faction.OfPlayer;
            try
            {
                List<Lord> blocking = new List<Lord>();
                foreach (Lord l in map.lordManager.lords.ToList())
                {
                    if (l.faction == null || l.faction == ally || l.faction == colony || !l.AnyActivePawn) continue;
                    LordJob job = l.LordJob;
                    if (job != null && (!job.CanBlockHostileVisitors || job is LordJob_VoluntarilyJoinable)) continue;
                    if (!l.faction.HostileTo(ally) || l.faction.HostileTo(colony)) continue;
                    blocking.Add(l);
                }
                // Destroying a pre-existing lord's pawns would lose them from the world for good; the case skips those instead of mutating.
                if (blocking.Any(l => l.loadID != aidFixtureLordId)) return false;
                int contexts = AidComp.contexts.Count, parties = WorldParty.All.Count, chronicle = AidComp.chronicle.Revision;
                List<(CompSettlementLife life, float fame, float garrison)> towns =
                    AidComp.activeSettlements.Where(s => s != null).Select(s => (s, s.fame, s.garrison)).ToList();
                // Contexts first, as AidMark.Cleanup does: Notify_LordRemoved then finds no context and settles nothing.
                HashSet<int> lordIds = blocking.Select(l => l.loadID).ToHashSet();
                List<IncidentContext> dropped = AidComp.contexts.Where(c => lordIds.Contains(c.lordId)).ToList();
                foreach (IncidentContext c in dropped) AidComp.contexts.Remove(c);
                foreach (Lord l in blocking)
                {
                    foreach (Pawn p in l.ownedPawns.ToList())
                        if (!p.Destroyed) p.Destroy();
                    if (map.lordManager.lords.Contains(l)) map.lordManager.RemoveLord(l);
                }
                AidOk(AidComp.contexts.Count == contexts - dropped.Count,
                    $"clearing the hostile visitors left {AidComp.contexts.Count} contexts, expected {contexts - dropped.Count}");
                AidOk(WorldParty.All.Count == parties, $"clearing the hostile visitors changed the party count: {parties} -> {WorldParty.All.Count}");
                AidOk(AidComp.chronicle.Revision == chronicle, "clearing the hostile visitors wrote to the chronicle");
                foreach ((CompSettlementLife life, float fame, float garrison) in towns)
                    AidOk(Near(life.fame, fame) && Near(life.garrison, garrison),
                        $"clearing the hostile visitors changed {life.Settlement.Label}: fame {fame} -> {life.fame}, garrison {garrison} -> {life.garrison}");
            }
            catch (Exception e)
            {
                LWLog.Message($"[aid] clearing the hostile visitors threw {e.Message}");
                return false;
            }
            return !NeutralGroupIncidentUtility.AnyBlockingHostileLord(map, ally);
        }

        /// <summary>Stage 2's proof that a refused clear changed nothing: the lord, its people, its context and the
        /// pawn roster are all still there.</summary>
        private static void AidStageRefusalHeld(Map map, HashSet<int> rosterBefore)
        {
            Lord l = aidStagedLord;
            AidOk(l != null && map.lordManager.lords.Contains(l), "the refused clear removed the staged lord");
            AidOk(l != null && l.ownedPawns.All(p => !p.Destroyed && p.Spawned), "the refused clear removed the staged lord's pawns");
            AidOk(l != null && AidComp.contexts.Any(c => c.lordId == l.loadID), "the refused clear dropped the staged lord's context");
            var now = new HashSet<int>(Find.WorldPawns.AllPawnsAliveOrDead.Select(p => p.thingIDNumber));
            AidOk(now.SetEquals(rosterBefore), $"the refused clear changed the world pawn roster ({rosterBefore.Count} -> {now.Count})");
        }

        /// <summary>Regression for the rig's temporaries: a generated pawn the helpers destroy must leave the world
        /// roster untouched, or a rejected temporary rides the halfway save into later cases.</summary>
        private static void AidRejectedPawnRegression()
        {
            var before = new HashSet<int>(Find.WorldPawns.AllPawnsAliveOrDead.Select(p => p.thingIDNumber));
            // Without relatives: those are new world pawns of their own.
            Pawn p = PawnGenerator.GeneratePawn(new PawnGenerationRequest(PawnKindDefOf.Colonist, Faction.OfPlayer, forceGenerateNewPawn: true, canGeneratePawnRelations: false));
            AidRig.DiscardGeneratedPawn(p);
            var after = new HashSet<int>(Find.WorldPawns.AllPawnsAliveOrDead.Select(p => p.thingIDNumber));
            AidOk(after.SetEquals(before), $"the rejected temporary changed the world roster (+{after.Except(before).Count()}, -{before.Except(after).Count()})");
        }

        private static void AidBeforeSave()
        {
            aidAcross = null;
            Map map = Find.AnyPlayerHomeMap;
            if (map == null) return;
            aidNow = new List<string>();
            aidSkipNow = null;
            BridgeStats stats = BridgeStats.Take(); // the call and the exit below count; neither is the world's
            AidVisitStatics visitStatics = AidVisitStatics.Take();
            var rosterBefore = new HashSet<int>(Find.WorldPawns.AllPawnsAliveOrDead.Select(p => p.thingIDNumber));
            AidMark mark = AidMark.Take(map);
            AidRig r = null;
            var setAside = new List<(Lord lord, int index)>();
            try
            {
                AidRejectedPawnRegression();
                r = AidRig.Make(map);
                if (r == null)
                {
                    aidNow.Add("a9: no ally with two towns in reach: " + AidRig.WhyNot);
                    return;
                }
                if (r.TempNegotiatorId >= 0) mark.TrackPawns(new[] { r.TempNegotiatorId });
                r.Garrisons(400f, 0f);
                if (!AidStageHostileVisitor(map, r)) return;
                mark.TrackPawns(aidStagedPawns);
                // Set aside only pre-existing blockers; keep the staged lord so stage 2 still refuses it.
                AidSetAsideHostileLords(map, r.A, aidStagedLord, setAside);
                // The case clears only its fixture, without touching the set-aside lords' pawns.
                var rosterPreClear = new HashSet<int>(Find.WorldPawns.AllPawnsAliveOrDead.Select(p => p.thingIDNumber));
                if (NeutralGroupIncidentUtility.AnyBlockingHostileLord(map, r.A) && !AidClearHostileLords(map, r.A))
                {
                    if (aidStageMode == 2) AidStageRefusalHeld(map, rosterPreClear);
                    AidSkip("a hostile lord that is not the case's fixture is on the map; the case leaves it alone");
                    return;
                }
                visitStatics.Restore();
                Patch_PawnGenerator_FreshUnrelated.Enable();
                AidCall c;
                try
                {
                    c = AidMakeCall(r);
                }
                finally
                {
                    Patch_PawnGenerator_FreshUnrelated.Disable();
                }
                if (c == null) return;
                if (c.pawns.Count < 2) aidNow.Add($"only {c.pawns.Count} pawns came");
                else c.pawns[0].ExitMap(false, Rot4.Invalid);
                mark.TrackPawns(c.pawns.Select(p => p.thingIDNumber));
                aidAcross = new AidAcross
                {
                    rig = r, mark = mark, problems = aidNow, lordId = c.lord.loadID, ctxId = c.ctx.id, callerId = c.ctx.callerId, t1Id = r.T1.Settlement.ID, exited = c.ctx.pawnsExited,
                    strengthPaid = c.ctx.strengthPaid, generatedPower = c.ctx.generatedPower, exitedPower = c.ctx.exitedPower, garrison = r.T1.garrison,
                    fixturePawns = aidStagedPawns.Concat(c.pawns.Select(p => p.thingIDNumber)).Concat(r.TempNegotiatorId >= 0 ? new[] { r.TempNegotiatorId } : Enumerable.Empty<int>()).ToHashSet(), rosterBefore = rosterBefore,
                };
            }
            catch (Exception e)
            {
                aidNow.Add("threw " + e);
            }
            finally
            {
                try { AidRestoreLords(map, setAside, what => aidNow.Add(what)); }
                catch (Exception e) { aidNow.Add("restoring set-aside lords threw " + e.Message); }
                try
                {
                    if (aidAcross == null)
                    {
                        mark.Cleanup(map);
                        r?.Dispose();
                    }
                }
                catch (Exception e)
                {
                    aidNow.Add("cleanup threw " + e.Message);
                }
                finally
                {
                    visitStatics.Restore(); // the returns above skip the checkpoint; every exit puts the counters back
                    CloseCounters(stats, aidNow, "a9 before the save");
                    if (aidAcross == null) AidDone("a9", aidNow, aidSkipNow);
                }
            }
        }

        private static void AidAfterReload()
        {
            AidAcross a = aidAcross;
            if (a == null) return;
            aidAcross = null;
            aidNow = a.problems; // what failed before the save is still a failure
            aidSkipNow = null;
            BridgeStats stats = BridgeStats.Take(); // the exits below make a return band; the cleanup takes it away, not its count
            AidVisitStatics visitStatics = AidVisitStatics.Take();
            Map map = Find.AnyPlayerHomeMap;
            int chronicleMark = AidComp.NextId();
            try
            {
                LivingWorldComponent comp = AidComp;
                Lord lord = map.lordManager.lords.FirstOrDefault(l => l.loadID == a.lordId);
                IncidentContext ctx = comp.contexts.FirstOrDefault(c => c.id == a.ctxId);
                AidOk(lord != null && ctx != null && ctx.lordId == a.lordId && ctx.kind == ContextKind.Aid, $"after the reload lord {lord != null}, context {ctx != null}");
                if (lord != null && ctx != null)
                {
                    AidOk(ctx.callerId == a.callerId && Near(ctx.strengthPaid, a.strengthPaid, 0.001f) && Near(ctx.generatedPower, a.generatedPower, 0.001f) && Near(ctx.exitedPower, a.exitedPower, 0.001f) && ctx.pawnsExited == a.exited,
                        $"the context changed across the save: caller {ctx.callerId}/{a.callerId}, paid {ctx.strengthPaid:F2}/{a.strengthPaid:F2}, generated {ctx.generatedPower:F2}/{a.generatedPower:F2}, exited {ctx.exitedPower:F2}/{a.exitedPower:F2}");
                    var t1 = LivingWorldComponent.WorldObjectById(a.t1Id) as Settlement;
                    CompSettlementLife life = t1?.GetComponent<CompSettlementLife>();
                    AidOk(life != null && Near(life.garrison, a.garrison), $"the garrison changed across the save ({a.garrison:F2} -> {life?.garrison:F2})");
                    var before = new HashSet<int>(WorldParty.All.Select(p => p.ID));
                    int mark = comp.NextId();
                    foreach (Pawn p in lord.ownedPawns.ToList())
                        if (p.Spawned) p.ExitMap(false, Rot4.Invalid);
                    List<WorldParty> bands = t1 == null ? new List<WorldParty>() : NewBands(before, t1);
                    float expected = a.strengthPaid * Mathf.Clamp01(ctx.exitedPower / ctx.generatedPower);
                    AidOk(bands.Count == 1 && Near(bands[0].strength, expected), $"{bands.Count} bands after the exits, strength {(bands.Count > 0 ? bands[0].strength.ToString("F2") : "-")}, want {expected:F2}");
                    AidOk(NewEntries(mark, LWChronicleDefOf.LW_AllyCameToAid).Count + NewEntries(mark, LWChronicleDefOf.LW_AllyFellForColony).Count == 1, "not exactly one chronicle entry");
                    AidOk(life != null && Near(life.garrison, a.garrison), $"the garrison after the exits is {life?.garrison:F2}, one debit left it at {a.garrison:F2}");
                }
            }
            catch (Exception e)
            {
                aidNow.Add("threw " + e);
            }
            try
            {
                a.mark.Cleanup(map);
                AidComp.chronicle.RollbackAfter(chronicleMark); // the entry the group's exits wrote is not the world's
                a.rig.Dispose();
                AidRosterHeld(a);
            }
            catch (Exception e)
            {
                aidNow.Add("cleanup threw " + e.Message);
            }
            visitStatics.Restore();
            CloseCounters(stats, aidNow, "a9 after the reload");
            AidDone("a9", aidNow, null);
        }

        /// <summary>After the reload the roster must hold every pawn the world had before the case and none of the
        /// ones the case spawned.</summary>
        private static void AidRosterHeld(AidAcross a)
        {
            var roster = Find.WorldPawns.AllPawnsAliveOrDead;
            var rosterIds = roster.Select(p => p.thingIDNumber).ToHashSet();
            var kept = a.fixturePawns.Intersect(rosterIds).ToList();
            AidOk(kept.Count == 0, $"the world roster kept fixture pawns: {string.Join(", ", kept)}");
            var lost = a.rosterBefore.Except(rosterIds).ToList();
            AidOk(lost.Count == 0, $"the world roster lost pre-existing pawns: {string.Join(", ", lost)}");
            var extra = rosterIds.Except(a.rosterBefore).Except(a.fixturePawns).ToList();
            AidOk(extra.Count == 0, $"the world roster kept an untracked pawn: {string.Join(", ", extra)}");
        }

        // ---- a10 a world prepared for removal ----

        private static void A10Prepared(Map map)
        {
            using AidRig r = AidRig.Make(map);
            if (r == null)
            {
                AidSkip("no ally with two towns in reach: " + AidRig.WhyNot);
                return;
            }
            r.Garrisons(800f, 0f);
            AidCall c = AidMakeCall(r);
            if (c == null) return;
            Pawn[] roster = c.pawns.Where(p => p.Spawned && !p.Dead && p.GetLord() == c.lord).ToArray();
            if (roster.Length < 2)
            {
                AidSkip($"need at least two living, spawned aid pawns for death and exit; got {roster.Length}");
                return;
            }
            LivingWorldComponent comp = AidComp;
            int mark = comp.NextId(), deeds = comp.deeds.Count;
            var before = new HashSet<int>(WorldParty.All.Select(p => p.ID));
            float garrison = r.T1.garrison;
            bool wasPrepared = comp.preparedForRemoval;
            Pawn[] casualties = roster.Take(roster.Length / 2).ToArray();
            Pawn[] survivors = roster.Skip(casualties.Length).ToArray();
            comp.preparedForRemoval = true;
            try
            {
                foreach (Pawn p in casualties) p.Kill(null);
                foreach (Pawn p in survivors)
                    if (p.Spawned) p.ExitMap(false, Rot4.Invalid);
            }
            finally
            {
                comp.preparedForRemoval = wasPrepared;
            }
            AidOk(casualties.All(p => p.Dead && !p.Spawned), "an aid pawn did not die on the map");
            AidOk(survivors.All(p => !p.Dead && !p.Spawned && Find.WorldPawns.Contains(p)), "an aid survivor did not exit to the world alive");
            Log.Message($"{AidTag}a10: deaths {string.Join(", ", casualties.Select(p => p.ThingID))}; exits {string.Join(", ", survivors.Select(p => p.ThingID))}");
            AidOk(!map.lordManager.lords.Contains(c.lord), "the lord is still there");
            AidOk(NewBands(before, r.T1.Settlement).Count == 0, "a party came home in a prepared world");
            AidOk(NewEntries(mark, LWChronicleDefOf.LW_AllyCameToAid).Count + NewEntries(mark, LWChronicleDefOf.LW_AllyFellForColony).Count == 0, "a chronicle entry in a prepared world");
            AidOk(comp.deeds.Count == deeds, "a deed in a prepared world");
            AidOk(Near(r.T1.garrison, garrison), $"the garrison changed from {garrison:F2} to {r.T1.garrison:F2}");
        }

        // ---- t-aid (agency): a held town's levy ----

        /// <summary>A held free town answers the call: its unrest rises with the share taken, and stops at 1.</summary>
        internal static void TAid(Settlement held, Action<string> fail)
        {
            Map map = Find.AnyPlayerHomeMap;
            var problems = new List<string>();
            aidNow = problems;
            aidSkipNow = null;
            var mark = AidMark.Take(map);
            LivingWorldComponent comp = AidComp;
            // The option this case clicks is vanilla's, and vanilla turns it off outside the ally kind's arrival temperature range
            // (FactionDialogMaker.RequestMilitaryAidOption). TributaryChecks.AidFixture picks a town that can answer here; if one ever cannot, say why.
            string blocked = TributaryChecks.AidNoAnswer(held, map);
            if (blocked != null) problems.Add($"the town cannot answer a call for aid here: {blocked}");
            else using (AidRig r = AidRig.ForTown(map, held))
            {
                try
                {
                    if (r == null) problems.Add("no negotiator, or the town has no faction");
                    else
                    {
                        r.Garrisons(400f);
                        r.T1.unrest = 0.3f;
                        float sendable = MilitaryAid.Sendable(r.T1, comp.ExistingStateFor(r.A));
                        AidCall c = AidMakeCall(r);
                        if (c != null)
                        {
                            float paid = c.ctx.strengthPaid;
                            AidOk(c.ctx.originId == held.ID && paid <= sendable + 0.01f && c.ctx.points < 800f, $"origin {c.ctx.originId}, points {c.ctx.points:F1}, sendable {sendable:F1}");
                            float want = 0.3f + Tuning.T.aidLevyUnrest * paid / 400f;
                            AidOk(Near(r.T1.unrest, want, 1e-4f), $"unrest {r.T1.unrest:F4}, want {want:F4}");
                            string levy = "LW_MilAid_LetterLevy".Translate(held.Label.Named("TOWN")).Resolve();
                            AidOk(Find.LetterStack.LettersListForReading.OfType<ChoiceLetter>().Any(l => l.Text.Resolve().Contains(levy)), "no letter mentions the levy");
                            // At the top the levy stops: clamped to 1.
                            mark.Cleanup(map);
                            r.A.lastMilitaryAidRequestTick = -9999999;
                            r.MakeAlly();
                            r.Garrisons(400f);
                            r.T1.unrest = 0.99f;
                            Tuning.T.aidLevyUnrest = 1f;
                            AidCall again = AidMakeCall(r);
                            if (again != null) AidOk(Near(r.T1.unrest, 1f, 1e-4f), $"unrest {r.T1.unrest:F4} at the top, want 1");
                        }
                    }
                }
                catch (Exception e)
                {
                    problems.Add("threw " + e);
                }
                finally
                {
                    try
                    {
                        mark.Cleanup(map);
                    }
                    catch (Exception e)
                    {
                        problems.Add("cleanup threw " + e.Message);
                    }
                    MilitaryAid.TestArrival = null;
                }
            }
            if (problems.Count == 0) Log.Message(AidTag + "t-aid: PASS");
            else
            {
                string text = string.Join("; ", problems);
                Log.Message($"{AidTag}t-aid: FAIL {text}");
                fail(text);
            }
        }
    }
}
