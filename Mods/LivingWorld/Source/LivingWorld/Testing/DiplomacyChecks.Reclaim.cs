using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace LivingWorld.Testing
{
    /// <summary>
    /// Reclaim wars (specs/reclaim.md): claims, the pair cache, drift, the aggressor, the war chance and cause, the band's target weight, the ruler's goal, the reclaimed
    /// chronicle entry, the lines and the setting. The scenario is one pair (A, H) and a third faction X, with natural claims neutralised; every case starts from
    /// <see cref="ReclaimReset"/> and ends in <see cref="ReclaimCleanUp"/>. k12 only observes, after the halfway reload.
    /// </summary>
    public static partial class DiplomacyChecks
    {
        private const int ReclaimExpected = 13;
        private static int reclaimCases, reclaimMetricLines;
        private static bool reclaimSkipped; // v0.4 s13 drift hardening: the fixture found no pair in this world — the cases are not judged
        private static bool kReady;
        private static Faction kA, kH, kX;
        private static FactionState ksA, ksH, ksX;
        private static CompSettlementLife kF, kF2, kT, kT2, kX1, kX2;
        private static readonly List<CompSettlementLife> kTowns = new List<CompSettlementLife>();
        private static readonly List<(CompSettlementLife town, int origin, int occupied)> kNeutral = new List<(CompSettlementLife, int, int)>();
        private static readonly List<KTownSnap> kTownSnaps = new List<KTownSnap>();
        private static readonly List<KFactionSnap> kFactionSnaps = new List<KFactionSnap>();
        private static readonly List<(Faction a, Faction b, int goodwill, FactionRelationKind kind)> kPairSnaps = new List<(Faction, Faction, int, FactionRelationKind)>();
        private static (float drift, float warFactor, float targetFactor, float goalWeight) kTune;
        private static (bool reclaimWars, bool simulateDiplomacy) kSet;
        private static readonly HashSet<int> kStartWars = new HashSet<int>();
        /// <summary>The wars A, H or X were in when the cases began: ended (the flag only, no chronicle) while a case runs, active again after it.</summary>
        private static readonly List<War> kSuspended = new List<War>();
        private static readonly List<TributaryRecord> kStubs = new List<TributaryRecord>();
        // k12, across the reload.
        private static int kMarkTown = -1, kMarkClaimant = -1, kMarkOwner = -1, kMarkOrigin, kMarkOccupied, kMarkTick, kMarkLines;
        private static readonly FieldInfo kRandSeed = typeof(Rand).GetField("seed", BindingFlags.NonPublic | BindingFlags.Static);
        private static readonly FieldInfo kRandIterations = typeof(Rand).GetField("iterations", BindingFlags.NonPublic | BindingFlags.Static);

        private sealed class KTownSnap
        {
            public CompSettlementLife town;
            public Faction owner;
            public int origin, occupied;
            public float population, garrison, prosperity, unrest, food;
            public CaptiveNews captiveNews;
            public bool initialized;
        }

        private sealed class KFactionSnap
        {
            public FactionState fs;
            public List<Grievance> grievances;
            public RulerGoalKind goal;
            public int goalTargetId, goalSince, goalProgress, rulerThingId;
            public float warWeariness, treasury, strength;
            public bool defeated;
        }

        private static void KExpect(string c, bool ok, string what)
        {
            if (!ok) problems.Add($"reclaim {c}: {what}");
        }

        /// <summary>Verse.Rand's seed and draw count (private), as the determinism log reads them: "no draw" is the pair equal before and after.</summary>
        private static (object seed, object iterations) RandState() => (kRandSeed.GetValue(null), kRandIterations.GetValue(null));

        /// <summary>The chronicle entries about T and T2 (a plunder, a repulse, a capture, a razing) are not wanted here: every capture, whichever def.</summary>
        private static int Captures() => hComp.chronicle.entries.Count(e => e.def == LWChronicleDefOf.LW_SettlementCaptured || e.def == LWChronicleDefOf.LW_SettlementReclaimed);

        private static int LastEntryId() => hComp.chronicle.entries.Count == 0 ? -1 : hComp.chronicle.entries[hComp.chronicle.entries.Count - 1].id;

        private static List<ChronicleEntry> EntriesSince(int id, ChronicleEventDef def, CompSettlementLife town = null) =>
            hComp.chronicle.entries.Where(e => e.id > id && e.def == def && (town == null || e.worldObjectId == town.Settlement.ID)).ToList();

        private static string ReclaimMetrics()
        {
            string line = Claims.MetricsLine(LivingWorldComponent.Instance);
            if (line != null) reclaimMetricLines++;
            return line;
        }

        /// <summary>An NPC pair's standing set directly, as <see cref="PutRelation"/> does for the colony: both sides' goodwill and kind, each side told of its kind changing, no letter.</summary>
        private static bool kBreakAllies;

        private static void PutPair(Faction a, Faction b, int goodwill, FactionRelationKind kind)
        {
            FactionRelation ab = a.RelationWith(b), ba = b.RelationWith(a);
            FactionRelationKind wasA = ab.kind, wasB = ba.kind;
            ab.baseGoodwill = ba.baseGoodwill = goodwill;
            ab.kind = ba.kind = kind;
            if (wasA != kind) a.Notify_RelationKindChanged(b, wasA, canSendLetter: false, reason: null, GlobalTargetInfo.Invalid, out _);
            if (wasB != kind) b.Notify_RelationKindChanged(a, wasB, canSendLetter: false, reason: null, GlobalTargetInfo.Invalid, out _);
        }

        /// <summary>The town's origin is <paramref name="f"/>, whoever holds it now: a claim of f on it (when the holder is another). The pair cache is rebuilt.</summary>
        private static void Claim(CompSettlementLife t, Faction f)
        {
            t.originalFactionId = f.loadID;
            Claims.Rebuild(hComp);
        }

        /// <summary>A Held record of a free town the colony holds, made up for the case (<paramref name="client"/> owns the town, <paramref name="old"/> were its masters); removed in the clean-up.</summary>
        private static TributaryRecord Stub(int townId, Faction client, Faction old)
        {
            var r = new TributaryRecord { state = TributaryState.Held, settlementId = townId, clientFactionId = client.loadID, oldFactionId = old.loadID };
            hComp.tributaries.Add(r);
            kStubs.Add(r);
            return r;
        }

        private static void Unstub(TributaryRecord r)
        {
            hComp.tributaries.Remove(r);
            kStubs.Remove(r);
        }

        private static void KSetting(bool on) => LivingWorldMod.Stored.reclaimWars = on;

        private static void KEndNewWars()
        {
            foreach (War w in hComp.wars)
                if (w.Active && !kStartWars.Contains(w.id)) Diplomacy.EndWar(w, null);
        }

        // ---- Fixture, reset, clean-up ----------------------------------------------------------------------------------------------

        private static void ReclaimChecks()
        {
            reclaimCases = 0;
            reclaimSkipped = false;
            kReady = false;
            try
            {
                if (!ReclaimFixture()) return;
                KCase("k1 claimant", K1Claimant);
                KCase("k2 cache", K2Cache);
                KCase("k3 drift", K3Drift);
                KCase("k4 war chance", K4WarChance);
                KCase("k5 aggressor and cause", K5AggressorAndCause);
                KCase("k6 target choice", K6TargetChoice);
                KCase("k7 ruler's goal", K7Goal);
                KCase("k8 reclaimed", K8Reclaimed);
                KCase("k9 history lines", K9Lines);
                KCase("k10 setting and Off", K10Setting);
                KCase("k11 held-town guard", K11HeldGuard);
                KCase("k13 client pair", K13ClientPair);
            }
            catch (Exception e)
            {
                problems.Add($"reclaim: {e.GetType().Name}: {e.Message}\n{e.StackTrace}");
            }
            finally
            {
                try
                {
                    ReclaimTakeDown();
                }
                catch (Exception e)
                {
                    problems.Add($"reclaim: the fixture could not be taken down: {e.GetType().Name}: {e.Message}");
                }
            }
        }

        private static void KCase(string name, Action body)
        {
            int before = problems.Count;
            bool done = false;
            try
            {
                ReclaimReset();
                if (kBreakAllies)
                    for (int i = 3; i < kPairSnaps.Count; i++)
                        KExpect("k0", kPairSnaps[i].a.RelationKindWith(kPairSnaps[i].b) != FactionRelationKind.Ally, $"{kPairSnaps[i].a.Name} and {kPairSnaps[i].b.Name} are allied while case '{name}' runs");
                body();
                done = true;
            }
            catch (Exception e)
            {
                problems.Add($"reclaim {name}: {e.GetType().Name}: {e.Message}\n{e.StackTrace}");
            }
            finally
            {
                try
                {
                    ReclaimCleanUp();
                }
                catch (Exception e)
                {
                    problems.Add($"reclaim {name}: clean-up: {e.GetType().Name}: {e.Message}");
                }
            }
            if (done) reclaimCases++;
            Log.Message($"[LivingWorld:test] reclaim: case '{name}' done, {problems.Count - before} problems");
        }

        private static bool ReclaimFixture()
        {
            LivingWorldComponent comp = hComp;
            // The hire and siege fixtures' factions (the enemy, the hirers, the foe) are left out; a world with too few other factions widens the pick to them. The wars
            // of A, H and X (a generated world is full of old feuds, and a faction at two wars cannot declare a third) are suspended while a case runs and are back after it.
            bool Special(Faction f) => f == hEnemy || f == hFoe || f == sB || f == sB2 || hHirers.Contains(f);
            bool Eligible(Faction f, bool strict, bool allies = false) =>
                FactionState.IsSimulated(f) && Diplomacy.Diplomatic(f) && !Tributaries.IsClient(f) && !Tributaries.WasClient(f) && !(strict && Special(f))
                && !comp.tributaries.Any(r => r.state == TributaryState.Held && (r.oldFactionId == f.loadID || r.clientFactionId == f.loadID))
                && (allies || !Find.FactionManager.AllFactionsListForReading.Any(o => o != f && Diplomacy.Diplomatic(o) && f.RelationKindWith(o) == FactionRelationKind.Ally));
            // Vanilla keeps the goodwill of some kinds apart (the Empire, a permanently hostile kind): their war and peace cannot be made, so the three cannot be such a pair.
            bool Tied(Faction p, Faction q) => p.CanChangeGoodwillFor(q, -1) && q.CanChangeGoodwillFor(p, -1) && p.CanChangeGoodwillFor(q, 1) && q.CanChangeGoodwillFor(p, 1);
            List<CompSettlementLife> Towns(Faction f) => comp.activeSettlements.Where(s => s.Active && s.Settlement.Faction == f && !SettlementOps.Protected(s.Settlement)
                && s.Settlement != hTarget && (sT == null || s != sT) && (sFrom == null || s != sFrom)).ToList();
            int tried = 0;
            // Pass 0 leaves the hire and siege fixtures' factions out, pass 1 takes them in; a world of few factions (a short history keeps the starting set) may still have no pair left
            // whose towns are in reach of each other, so pass 2 also takes factions with allies and breaks those alliances for the case (put back with the pairs, below).
            for (int pass = 0; pass < 3; pass++)
            {
                bool strict = pass == 0, allies = pass == 2;
                List<Faction> eligible = Find.FactionManager.AllFactionsListForReading.Where(f => Eligible(f, strict, allies)).OrderBy(f => f.loadID).ToList();
                foreach (Faction a in eligible)
                {
                    foreach (Faction h in eligible)
                    {
                        if (a == h || !Tied(a, h)) continue;
                        tried++;
                        List<CompSettlementLife> aTowns = Towns(a), hTowns = Towns(h);
                        if (hTowns.Count < 3 || aTowns.Count < 2) continue;
                        Settlement aCapital = SettlementOps.CapitalOf(a), hCapital = SettlementOps.CapitalOf(h);
                        Faction x = eligible.FirstOrDefault(o => o != a && o != h && Tied(a, o) && Tied(h, o) && a.RelationKindWith(o) != FactionRelationKind.Ally && Towns(o).Count >= 2);
                        if (x == null) continue;
                        foreach (CompSettlementLife f in aTowns)
                        {
                            if (f.Settlement == aCapital) continue;
                            List<CompSettlementLife> reach = hTowns.Where(t => t.Settlement != hCapital && Find.WorldGrid.ApproxDistanceInTiles(f.Settlement.Tile, t.Settlement.Tile) <= Military.MaxRaidRange
                                && Find.WorldReachability.CanReach(f.Settlement.Tile, t.Settlement.Tile)).ToList();
                            if (reach.Count < 2) continue;
                            kA = a;
                            kH = h;
                            kX = x;
                            kF = f;
                            kF2 = aTowns.First(t => t != f);
                            kT = reach[0];
                            kT2 = reach[1];
                            List<CompSettlementLife> xTowns = Towns(x);
                            kX1 = xTowns[0];
                            kX2 = xTowns[1];
                            if (!strict) Log.Message("[LivingWorld:test] reclaim: the fixture uses factions of the hire or siege fixtures (too few others)");
                            kBreakAllies = allies;
                            goto found;
                        }
                    }
                }
            }
            foreach (Faction f in Find.FactionManager.AllFactionsListForReading.Where(f => FactionState.IsSimulated(f)))
                Log.Message($"[LivingWorld:test] reclaim: no fixture, {f.Name} diplomatic={Diplomacy.Diplomatic(f)} client={Tributaries.IsClient(f) || Tributaries.WasClient(f)} special={Special(f)} " +
                    $"allies={Find.FactionManager.AllFactionsListForReading.Count(o => o != f && Diplomacy.Diplomatic(o) && f.RelationKindWith(o) == FactionRelationKind.Ally)} towns={Towns(f).Count} all={SettlementOps.SettlementCount(f)}");
            {
                List<Faction> el = Find.FactionManager.AllFactionsListForReading.Where(f => Eligible(f, false)).OrderBy(f => f.loadID).ToList();
                foreach (Faction a in el)
                    foreach (Faction h in el)
                    {
                        if (a == h) continue;
                        int best = 0;
                        Settlement hCap = SettlementOps.CapitalOf(h), aCap = SettlementOps.CapitalOf(a);
                        foreach (CompSettlementLife f in Towns(a))
                        {
                            if (f.Settlement == aCap) continue;
                            int n = Towns(h).Count(t => t.Settlement != hCap && Find.WorldGrid.ApproxDistanceInTiles(f.Settlement.Tile, t.Settlement.Tile) <= Military.MaxRaidRange
                                && Find.WorldReachability.CanReach(f.Settlement.Tile, t.Settlement.Tile));
                            best = System.Math.Max(best, n);
                        }
                        Log.Message($"[LivingWorld:test] reclaim: no fixture, pair A={a.Name} H={h.Name} aTowns={Towns(a).Count} hTowns={Towns(h).Count} bestReach={best} range={Military.MaxRaidRange} tied={Tied(a, h)}");
                    }
            }
            reclaimSkipped = true;
            Log.Message($"[LivingWorld:test] reclaim: SKIP the cases — the world gives no fixture (pairs tried: {tried}); the reclaim behaviour is not judged in this world");
            return false;
        found:
            ksA = comp.StateFor(kA);
            ksH = comp.StateFor(kH);
            ksX = comp.StateFor(kX);
            kSuspended.Clear();
            foreach (War w in comp.wars)
                if (w.Active && (w.Involves(kA.loadID) || w.Involves(kH.loadID) || w.Involves(kX.loadID))) kSuspended.Add(w);
            Log.Message($"[LivingWorld:test] reclaim: A {kA.Name} H {kH.Name} F {kF.Settlement.Label} F2 {kF2.Settlement.Label} T {kT.Settlement.Label} T2 {kT2.Settlement.Label} X {kX.Name}");
            // The neutralised set: every town of A, H or X and every town whose origin is one of them (the world's own claims must not touch the cases).
            kNeutral.Clear();
            var ids = new HashSet<int> { kA.loadID, kH.loadID, kX.loadID };
            foreach (CompSettlementLife s in comp.activeSettlements)
                if (s.Active && (ids.Contains(s.Settlement.Faction.loadID) || ids.Contains(s.originalFactionId))) kNeutral.Add((s, s.originalFactionId, s.occupiedSinceTicks));
            foreach ((CompSettlementLife town, int origin, int occupied) in kNeutral)
            {
                town.originalFactionId = town.Settlement.Faction.loadID;
                town.occupiedSinceTicks = -1;
            }
            Log.Message($"[LivingWorld:test] reclaim: neutralised {kNeutral.Count} towns");
            kTowns.Clear();
            kTowns.AddRange(new[] { kT, kT2, kF, kF2, kX1, kX2 });
            kTownSnaps.Clear();
            foreach (CompSettlementLife t in kTowns)
                kTownSnaps.Add(new KTownSnap
                {
                    town = t, owner = t.Settlement.Faction, origin = t.originalFactionId, occupied = t.occupiedSinceTicks, population = t.population, garrison = t.garrison,
                    prosperity = t.prosperity, unrest = t.unrest, food = t.Stock(LWDefOf.LW_Food), captiveNews = t.captiveNews, initialized = t.initialized,
                });
            kFactionSnaps.Clear();
            foreach (FactionState fs in new[] { ksA, ksH, ksX })
                kFactionSnaps.Add(new KFactionSnap
                {
                    fs = fs, grievances = fs.grievances.Select(g => new Grievance { otherFactionId = g.otherFactionId, amount = g.amount, reason = g.reason, sinceTicks = g.sinceTicks }).ToList(),
                    goal = fs.goal, goalTargetId = fs.goalTargetId, goalSince = fs.goalSince, goalProgress = fs.goalProgress, warWeariness = fs.warWeariness, treasury = fs.treasury,
                    strength = fs.strength, defeated = fs.faction.defeated, rulerThingId = fs.rulerThingId,
                });
            kPairSnaps.Clear();
            foreach ((Faction a, Faction b) in new[] { (kA, kH), (kA, kX), (kH, kX) }) kPairSnaps.Add((a, b, a.GoodwillWith(b), a.RelationKindWith(b)));
            if (kBreakAllies)
            {
                // An ally of A, H or X would answer a war of theirs: the alliances go for the case and come back with the pairs.
                foreach (Faction f in new[] { kA, kH, kX })
                    foreach (Faction o in Find.FactionManager.AllFactionsListForReading.Where(o => o != kA && o != kH && o != kX && Diplomacy.Diplomatic(o) && f.RelationKindWith(o) == FactionRelationKind.Ally).ToList())
                    {
                        kPairSnaps.Add((f, o, f.GoodwillWith(o), f.RelationKindWith(o)));
                        PutPair(f, o, 0, FactionRelationKind.Neutral);
                        Log.Message($"[LivingWorld:test] reclaim: the alliance of {f.Name} and {o.Name} is suspended for the cases");
                    }
            }
            kTune = (Tuning.T.reclaimDrift, Tuning.T.reclaimWarFactor, Tuning.T.reclaimTargetFactor, Tuning.T.reclaimGoalWeight);
            kSet = (LivingWorldMod.Stored.reclaimWars, LivingWorldMod.Stored.simulateDiplomacy);
            kReady = true;
            return true;
        }

        private static void KRestoreTowns()
        {
            foreach (KTownSnap s in kTownSnaps)
            {
                CompSettlementLife t = s.town;
                t.originalFactionId = s.origin;
                t.occupiedSinceTicks = s.occupied;
                t.population = s.population;
                t.garrison = s.garrison;
                t.prosperity = s.prosperity;
                t.unrest = s.unrest;
                t.stock[LWDefOf.LW_Food.index] = s.food;
                t.captiveNews = s.captiveNews;
                t.initialized = s.initialized;
            }
        }

        private static void KRestoreSnapshot()
        {
            KRestoreTowns();
            foreach (KFactionSnap s in kFactionSnaps)
            {
                FactionState fs = s.fs;
                fs.grievances.Clear();
                fs.grievances.AddRange(s.grievances.Select(g => new Grievance { otherFactionId = g.otherFactionId, amount = g.amount, reason = g.reason, sinceTicks = g.sinceTicks }));
                fs.goal = s.goal;
                fs.goalTargetId = s.goalTargetId;
                fs.goalSince = s.goalSince;
                fs.goalProgress = s.goalProgress;
                fs.rulerThingId = s.rulerThingId;
                fs.warWeariness = s.warWeariness;
                fs.treasury = s.treasury;
                fs.strength = s.strength;
                fs.faction.defeated = s.defeated;
            }
            foreach ((Faction a, Faction b, int goodwill, FactionRelationKind kind) in kPairSnaps) PutPair(a, b, goodwill, kind);
            Tuning.T.reclaimDrift = kTune.drift;
            Tuning.T.reclaimWarFactor = kTune.warFactor;
            Tuning.T.reclaimTargetFactor = kTune.targetFactor;
            Tuning.T.reclaimGoalWeight = kTune.goalWeight;
            LivingWorldMod.Stored.reclaimWars = kSet.reclaimWars;
            LivingWorldMod.Stored.simulateDiplomacy = kSet.simulateDiplomacy;
        }

        private static void ReclaimReset()
        {
            KRestoreSnapshot();
            foreach ((CompSettlementLife town, int origin, int occupied) in kNeutral)
            {
                town.originalFactionId = town.Settlement.Faction.loadID;
                town.occupiedSinceTicks = -1;
            }
            foreach (FactionState fs in new[] { ksA, ksH, ksX })
            {
                fs.goal = RulerGoalKind.Hold;
                fs.goalTargetId = -1;
                fs.rulerThingId = fs.faction.leader?.thingIDNumber ?? -1; // an heir of this very day has sworn nothing yet
            }
            KSetting(true);
            PutPair(kA, kH, 0, FactionRelationKind.Neutral);
            PutPair(kA, kX, 0, FactionRelationKind.Neutral);
            PutPair(kH, kX, 0, FactionRelationKind.Neutral);
            // The snapshot restore above put the allies back: they are suspended again for this case (the clean-up after it restores them).
            if (kBreakAllies)
                for (int i = 3; i < kPairSnaps.Count; i++) PutPair(kPairSnaps[i].a, kPairSnaps[i].b, 0, FactionRelationKind.Neutral);
            foreach (War w in kSuspended) w.ended = true;
            Battle.TestNoFall = false;
            Battle.TestFall = null;
            Battle.TestForceCapture = false;
            kStartWars.Clear();
            foreach (War w in hComp.wars) kStartWars.Add(w.id);
            Claims.ResetStatics();
            Diplomacy.ResetStatics();
            Claims.Rebuild(hComp);
        }

        private static void ReclaimCleanUp()
        {
            foreach (War w in hComp.wars)
                if (w.Active && !kStartWars.Contains(w.id)) Diplomacy.EndWar(w, null);
            foreach (War w in kSuspended) w.ended = false;
            foreach (KTownSnap s in kTownSnaps)
                if (s.town.Settlement.Faction != s.owner) SettlementOps.Capture(s.town.Settlement, s.owner);
            foreach (TributaryRecord r in kStubs.ToList()) Unstub(r);
            KRestoreSnapshot();
            Battle.TestNoFall = true;
            Battle.TestFall = null;
            Battle.TestForceCapture = false;
        }

        /// <summary>The cases are over: the towns the world had claims on have their origins back, and the counters start from nothing again.</summary>
        private static void ReclaimTakeDown()
        {
            if (!kReady) return;
            foreach ((CompSettlementLife town, int origin, int occupied) in kNeutral)
            {
                town.originalFactionId = origin;
                town.occupiedSinceTicks = occupied;
            }
            Claims.ResetStatics();
            Diplomacy.ResetStatics();
        }

        // ---- Cases ----------------------------------------------------------------------------------------------------------------

        private static void K1Claimant()
        {
            const string c = "k1";
            var rand = RandState();
            Claim(kT, kA);
            KExpect(c, Claims.ClaimantOf(kT) == kA.loadID, $"the claimant of a town of H founded by A is {Claims.ClaimantOf(kT)}, expected {kA.loadID}");
            kT.originalFactionId = kH.loadID;
            KExpect(c, Claims.ClaimantOf(kT) == -1, "a town held by its own founders has a claimant");
            kT.originalFactionId = int.MaxValue - 7;
            KExpect(c, Claims.ClaimantOf(kT) == -1, "an unknown faction is a claimant");
            Faction pirates = Find.FactionManager.AllFactionsListForReading.FirstOrDefault(f => f.def.permanentEnemy && !f.defeated);
            if (pirates == null) Log.Message("[LivingWorld:test] reclaim: k1 SKIP the permanent-enemy line (no such faction)");
            else
            {
                kT.originalFactionId = pirates.loadID;
                KExpect(c, Claims.ClaimantOf(kT) == -1, $"a permanent enemy ({pirates.Name}) is a claimant");
            }
            kT.originalFactionId = kX.loadID;
            kX.defeated = true;
            KExpect(c, Claims.ClaimantOf(kT) == -1, "a defeated faction is a claimant");
            kX.defeated = false;
            // Not Active (an uninitialised town): no claimant, and the direct scans do not count it.
            Claim(kT, kA);
            Claim(kT2, kA);
            kT.initialized = false;
            KExpect(c, Claims.ClaimantOf(kT) == -1, "a town that is not Active has a claimant");
            KExpect(c, Claims.CountNow(hComp, kA, kH) == 1, $"CountNow counted {Claims.CountNow(hComp, kA, kH)} claimed towns of H with one of two not Active, expected 1");
            Faction holder = Claims.StrongestHolder(hComp, ksA, out int n);
            KExpect(c, holder == kH && n == 1, $"StrongestHolder gave {holder?.Name} with {n} towns, expected {kH.Name} with 1");
            kT.initialized = true;
            // A client cannot claim; the town it holds is its old masters' claim.
            Claim(kT, kA);
            TributaryRecord stub = Stub(kF2.Settlement.ID, kA, kX);
            Claims.Rebuild(hComp);
            KExpect(c, Claims.ClaimantOf(kT) == -1, "a client faction is a claimant");
            KExpect(c, Claims.ClaimantOf(kF2) == kX.loadID, $"the claimant of the held town is {Claims.ClaimantOf(kF2)}, expected the old masters {kX.loadID}");
            Unstub(stub);
            Claim(kT, kA);
            KSetting(false);
            KExpect(c, Claims.ClaimantOf(kT) == -1, "a claimant with the setting off");
            KSetting(true);
            KExpect(c, RandState().Equals(rand), "a claims query drew from Rand");
        }

        private static void K2Cache()
        {
            const string c = "k2";
            var rand = RandState();
            Claim(kT, kA);
            KExpect(c, Claims.Count(kA, kH) == 1 && Claims.Count(kH, kA) == 0, $"counts A→H {Claims.Count(kA, kH)}, H→A {Claims.Count(kH, kA)}, expected 1 and 0");
            KExpect(c, Claims.CauseTown(kA, kH) == kT.Settlement, "the cause town of one claimed town is not that town");
            kT.population = 100f;
            kT2.population = 200f;
            Claim(kT2, kA);
            KExpect(c, Claims.Count(kA, kH) == 2 && Claims.CauseTown(kA, kH) == kT2.Settlement, $"two towns: count {Claims.Count(kA, kH)}, cause town {Claims.CauseTown(kA, kH)?.Label}, expected 2 and the more populous {kT2.Settlement.Label}");
            string many = "LW_WarCause_ReclaimMany".Translate(kT2.Settlement.Label, 1).Resolve();
            KExpect(c, Claims.CauseLabel(kA, kH) == many, $"the cause label is '{Claims.CauseLabel(kA, kH)}', expected '{many}'");
            KExpect(c, Claims.CountNow(hComp, kA, kH) == 2, $"CountNow {Claims.CountNow(hComp, kA, kH)}, expected 2");
            kT.population = kT2.population = 150f;
            Claims.Rebuild(hComp);
            CompSettlementLife lower = kT.Settlement.ID < kT2.Settlement.ID ? kT : kT2;
            KExpect(c, Claims.CauseTown(kA, kH) == lower.Settlement, $"equal populations: the cause town is {Claims.CauseTown(kA, kH)?.Label}, expected the lower id {lower.Settlement.Label}");
            KSetting(false);
            int tick = Claims.RebuiltTick, rebuilds = Claims.Rebuilds;
            Claims.Rebuild(hComp);
            KExpect(c, Claims.Count(kA, kH) == 0, $"with the setting off Rebuild left a count of {Claims.Count(kA, kH)}");
            KExpect(c, Claims.RebuiltTick == tick && Claims.Rebuilds == rebuilds, "with the setting off Rebuild counted itself");
            KSetting(true);
            KExpect(c, RandState().Equals(rand), "the cache drew from Rand");
        }

        private static (float carry, object inner, int goodwill) K3Run(bool on)
        {
            KSetting(on);
            Claims.Rebuild(hComp);
            Diplomacy.ResetStatics();
            PutPair(kA, kH, 0, FactionRelationKind.Neutral);
            Rand.PushState(4242);
            try
            {
                Diplomacy.PairDay(hComp, ksA, ksH, 0.25f);
                return (Diplomacy.CarryOf(kA, kH), RandState(), kA.GoodwillWith(kH));
            }
            finally
            {
                Rand.PopState();
            }
        }

        private static void K3Drift()
        {
            const string c = "k3";
            ksA.grievances.Clear();
            ksH.grievances.Clear();
            float drift = Tuning.T.reclaimDrift;
            void Compare(string what, float expected)
            {
                var off = K3Run(false);
                var on = K3Run(true);
                KExpect(c, Mathf.Abs((on.carry - off.carry) - expected) < 1e-5f, $"{what}: the carried drift differs by {on.carry - off.carry:F6}, expected {expected:F6}");
                KExpect(c, on.goodwill == 0 && off.goodwill == 0, $"{what}: goodwill moved ({off.goodwill} off, {on.goodwill} on); the case needs a drift under one point");
                KExpect(c, on.inner.Equals(off.inner), $"{what}: the claim drift drew from Rand");
            }
            Claim(kT, kA);
            Compare("A claims H", -0.25f * drift);
            ksA.goal = RulerGoalKind.Conquer;
            ksA.goalTargetId = kH.loadID;
            Compare("A's vow against H", 0f);
            ksA.goal = RulerGoalKind.Hold;
            ksA.goalTargetId = -1;
            Claim(kF2, kH);
            Compare("both claim", -0.5f * drift);
            KSetting(false);
            KExpect(c, Diplomacy.ClaimDrift(ksA, kH) == 0f, "ClaimDrift is not exactly 0 with the setting off");
            KSetting(true);
        }

        private static float Ratio(Func<float> value)
        {
            KSetting(false);
            float off = value();
            KSetting(true);
            float on = value();
            return on / off;
        }

        private static void K4WarChance()
        {
            const string c = "k4";
            var rand = RandState();
            ksA.warWeariness = 0f;
            Claim(kT, kA);
            float factor = Tuning.T.reclaimWarFactor;
            float ratio = Ratio(() => Diplomacy.WarChance(ksA, ksH, 1f));
            KExpect(c, Mathf.Abs(ratio / factor - 1f) < 1e-5f, $"the war chance of a claimant is {ratio:F4} times the other, expected {factor}");
            ksA.goal = RulerGoalKind.Conquer;
            ksA.goalTargetId = kH.loadID;
            ratio = Ratio(() => Diplomacy.WarChance(ksA, ksH, 1f));
            KExpect(c, Mathf.Abs(ratio - 1f) < 1e-5f, $"with a vow against H the claim changed the war chance by {ratio:F4}, expected 1 (a vow and a claim do not stack)");
            ksA.goal = RulerGoalKind.Prosper;
            ksA.goalTargetId = -1;
            ratio = Ratio(() => Diplomacy.WarChance(ksA, ksH, 1f));
            KExpect(c, Mathf.Abs(ratio / factor - 1f) < 1e-5f, $"for a Prosper ruler the claim changed the war chance by {ratio:F4}, expected {factor}");
            KExpect(c, RandState().Equals(rand), "WarChance drew from Rand");
        }

        private static void K5AggressorAndCause()
        {
            const string c = "k5";
            void Setup(float weariA, float weariH)
            {
                KEndNewWars();
                // The re-declare window would swallow the declaration under test: age the case's own fresh ends out of it.
                foreach (War w in hComp.wars)
                    if (!w.Active && w.Between(kA.loadID, kH.loadID))
                        w.endTicks = (int)(SimClock.Now - (long)(Tuning.T.warRedeclareDays + 1) * GenDate.TicksPerDay);
                ksA.warWeariness = weariA;
                ksH.warWeariness = weariH;
                PutPair(kA, kH, -50, FactionRelationKind.Neutral);
            }
            // (a) H is the more eager, A claims: A declares ("both chances are capped at 1: the claimant wins the tie").
            Claim(kT, kA);
            string label = Claims.CauseLabel(kA, kH);
            Setup(0.9f, 0f);
            int last = LastEntryId(), wars = Claims.StatReclaimWars, clientWars = Claims.StatClientWars;
            Diplomacy.ConsiderWar(hComp, ksH, ksA, 1e6f);
            War w = Diplomacy.ActiveWar(hComp, kA, kH);
            KExpect(c, w != null && w.factionA == kA.loadID, $"(a) the war is {(w == null ? "not declared" : w.factionA == kH.loadID ? "H's declaration" : "someone else's")}, expected A's");
            KExpect(c, w != null && w.cause == label, $"(a) the cause is '{w?.cause}', expected '{label}'");
            KExpect(c, EntriesSince(last, LWChronicleDefOf.LW_WarDeclared).Any(e => e.text.Contains(label)), "(a) no war declaration with the cause in the chronicle");
            KExpect(c, Claims.StatReclaimWars == wars + 1 && Claims.StatClientWars == clientWars, $"(a) counters: reclaim wars +{Claims.StatReclaimWars - wars}, client wars +{Claims.StatClientWars - clientWars}, expected +1 and +0");
            // (b) the same, off: H declares, for another cause.
            KSetting(false);
            Setup(0.9f, 0f);
            wars = Claims.StatReclaimWars;
            Diplomacy.ConsiderWar(hComp, ksH, ksA, 1e6f);
            w = Diplomacy.ActiveWar(hComp, kA, kH);
            KExpect(c, w != null && w.factionA == kH.loadID, $"(b) off: the war is {(w == null ? "not declared" : "A's declaration")}, expected H's");
            KExpect(c, w != null && w.cause != label && Claims.StatReclaimWars == wars, $"(b) off: the cause is '{w?.cause}' and reclaim wars +{Claims.StatReclaimWars - wars}");
            KSetting(true);
            // (c) A has sworn to conquer H: the vow is the cause, and it is not a reclaim war.
            if (kA.leader == null) Log.Message("[LivingWorld:test] reclaim: k5 SKIP (c): A has no leader");
            else
            {
                Setup(0.9f, 0f);
                ksA.goal = RulerGoalKind.Conquer;
                ksA.goalTargetId = kH.loadID;
                string vow = "LW_WarCause_RulerVow".Translate(kA.leader.Name.ToStringShort, Rulers.GoalLabel(hComp, ksA)).Resolve();
                wars = Claims.StatReclaimWars;
                Diplomacy.ConsiderWar(hComp, ksH, ksA, 1e6f);
                w = Diplomacy.ActiveWar(hComp, kA, kH);
                KExpect(c, w != null && w.cause == vow, $"(c) the cause is '{w?.cause}', expected the vow '{vow}'");
                KExpect(c, Claims.StatReclaimWars == wars, "(c) a vow war was counted as a reclaim war");
                ksA.goal = RulerGoalKind.Hold;
                ksA.goalTargetId = -1;
            }
            // (d) both claim: the more eager side (H) declares, the cause names the town A holds that H claims.
            Claim(kF2, kH);
            Setup(0.9f, 0f);
            Diplomacy.ConsiderWar(hComp, ksH, ksA, 1e6f);
            w = Diplomacy.ActiveWar(hComp, kA, kH);
            KExpect(c, w != null && w.factionA == kH.loadID, $"(d) the war is {(w == null ? "not declared" : "A's declaration")}, expected H's (both claim)");
            KExpect(c, w != null && w.cause.Contains(kF2.Settlement.Label), $"(d) the cause '{w?.cause}' does not name {kF2.Settlement.Label}");
            KEndNewWars();
            kF2.originalFactionId = kA.loadID;
            // (e) a weak claimant at the real pace: the eager side stays the aggressor (its chance is higher).
            Claim(kT, kA);
            ksA.strength = 100f;
            ksH.strength = 1000f;
            ksA.warWeariness = 0.95f;
            ksH.warWeariness = 0f;
            KSetting(false);
            bool pre = Diplomacy.AggressorOf(hComp, ksA, ksH, 1f) == ksH;
            float hChance = Diplomacy.WarChance(ksH, ksA, 1f);
            KSetting(true);
            KExpect(c, pre, "(e) precondition: with the setting off the more eager side (H) is not the aggressor");
            KExpect(c, Diplomacy.AggressorOf(hComp, ksA, ksH, 1f) == ksH, "(e) a weak claimant took over as the aggressor, which lowers the chance of a war");
            KExpect(c, Diplomacy.WarChance(ksH, ksA, 1f) == hChance, "(e) H's war chance changed by A's claim");
            Diplomacy.CauseFor(hComp, ksH, ksA, out bool reclaim);
            KExpect(c, !reclaim, "(e) H's war on A has a reclaim cause");
            // (f) a strong claimant at the real pace: it takes over.
            ksA.strength = 1000f;
            ksH.strength = 100f;
            ksH.warWeariness = 0f;
            float tA = ksA.TraitFactor(t => t.warPropensity), tH = ksH.TraitFactor(t => t.warPropensity);
            ksA.warWeariness = Mathf.Clamp01(1f - 0.9f * tH / tA);
            KSetting(false);
            pre = Diplomacy.AggressorOf(hComp, ksA, ksH, 1f) == ksH;
            KSetting(true);
            KExpect(c, pre, "(f) precondition: with the setting off H is not the more eager side");
            KExpect(c, Diplomacy.WarChance(ksA, ksH, 1f) > Diplomacy.WarChance(ksH, ksA, 1f), "(f) precondition: the claimant's war chance is not the higher");
            KExpect(c, Diplomacy.AggressorOf(hComp, ksA, ksH, 1f) == ksA, "(f) a strong claimant did not take over as the aggressor");
        }

        private static void K6TargetChoice()
        {
            const string c = "k6";
            var rand = RandState();
            PutPair(kA, kH, -80, FactionRelationKind.Hostile);
            if (!kA.HostileTo(kH))
            {
                Log.Message($"[LivingWorld:test] reclaim: k6 SKIP — A is not hostile to H even after putting the pair directly ({kA.Name}→{kH.Name}: goodwill {kA.GoodwillWith(kH)}, kind {kA.RelationKindWith(kH)})");
                PutPair(kA, kH, 0, FactionRelationKind.Neutral);
                return;
            }
            kT.stock[LWDefOf.LW_Food.index] = 1e6f;
            kT2.stock[LWDefOf.LW_Food.index] = 1e6f;
            float dT = Find.WorldGrid.ApproxDistanceInTiles(kF.Settlement.Tile, kT.Settlement.Tile), dT2 = Find.WorldGrid.ApproxDistanceInTiles(kF.Settlement.Tile, kT2.Settlement.Tile);
            float original = Tuning.T.reclaimTargetFactor;
            int rest = Tuning.T.raidRestDays;
            Tuning.T.raidRestDays = 0; // the weights are judged here: an earlier case may have fought over T2, which would rest
            try
            {
                foreach (float f in new[] { original, 1.5f }.Distinct())
                {
                    Tuning.T.reclaimTargetFactor = f;
                    string tag = $"factor {f}";
                    KSetting(false);
                    float q = (1f + 1f / f) / 2f;
                    kT.garrison = 0f;
                    float w0 = Military.TargetWeight(ksA, kT, dT), w2 = Military.TargetWeight(ksA, kT2, dT2);
                    float garrison = 60f * w0 / (q * w2) - 60f;
                    if (garrison < 0f)
                    {
                        problems.Add($"reclaim k6 {tag}: the setup would need a garrison of {garrison:F1} in T");
                        KSetting(true);
                        continue;
                    }
                    kT.garrison = garrison;
                    float off = Military.TargetWeight(ksA, kT, dT);
                    KExpect(c, Military.PickTarget(hComp, ksA, kF) == kT2, $"{tag}: another town outweighs T2 with the setting off");
                    KSetting(true);
                    Claim(kT, kA);
                    float on = Military.TargetWeight(ksA, kT, dT);
                    KExpect(c, Mathf.Abs(on / off / f - 1f) < 1e-5f, $"{tag}: a claimed town's weight is {on / off:F4} times the other, expected {f}");
                    KExpect(c, Military.PickTarget(hComp, ksA, kF) == kT, $"{tag}: the claimed town is not the band's target");
                    ksA.goal = RulerGoalKind.Conquer;
                    ksA.goalTargetId = kH.loadID;
                    Claims.Rebuild(hComp);
                    float onVow = Military.TargetWeight(ksA, kT, dT);
                    KSetting(false);
                    float offVow = Military.TargetWeight(ksA, kT, dT);
                    KSetting(true);
                    KExpect(c, Mathf.Abs(onVow / offVow / f - 1f) < 1e-5f, $"{tag}: with a vow against H the claim's factor is {onVow / offVow:F4}, expected {f} (they stack)");
                    ksA.goal = RulerGoalKind.Hold;
                    ksA.goalTargetId = -1;
                    kT.originalFactionId = kH.loadID;
                }
            }
            finally
            {
                Tuning.T.reclaimTargetFactor = original;
                Tuning.T.raidRestDays = rest;
            }
            KExpect(c, RandState().Equals(rand), "target choice drew from Rand");
        }

        private static void K7Goal()
        {
            const string c = "k7";
            Claim(kT, kA);
            Claim(kX1, kA);
            Claim(kX2, kA);
            Faction holder = Claims.StrongestHolder(hComp, ksA, out int n);
            KExpect(c, holder == kX && n == 2, $"StrongestHolder gave {holder?.Name} with {n} towns, expected {kX.Name} with 2");
            Claim(kT2, kA);
            holder = Claims.StrongestHolder(hComp, ksA, out n);
            Faction lower = kH.loadID < kX.loadID ? kH : kX;
            KExpect(c, holder == lower && n == 2, $"equal counts: StrongestHolder gave {holder?.Name} with {n}, expected the lower id {lower.Name} with 2");
            // The larger count wins whichever holder comes first in the world's order: H has two of the claimed towns now, X one.
            kX2.originalFactionId = kX.loadID;
            Claims.Rebuild(hComp);
            holder = Claims.StrongestHolder(hComp, ksA, out n);
            KExpect(c, holder == kH && n == 2, $"StrongestHolder gave {holder?.Name} with {n}, expected {kH.Name} with 2 (the larger count)");
            kT2.originalFactionId = kH.loadID;
            Claim(kX2, kA);
            PutPair(kA, kX, 90, FactionRelationKind.Ally);
            if (kA.RelationKindWith(kX) != FactionRelationKind.Ally)
            {
                Log.Message($"[LivingWorld:test] reclaim: k7 SKIP — A could not be put in alliance with X even directly ({kA.Name}→{kX.Name}: goodwill {kA.GoodwillWith(kX)}, kind {kA.RelationKindWith(kX)})");
                PutPair(kA, kX, 0, FactionRelationKind.Neutral);
                return;
            }
            holder = Claims.StrongestHolder(hComp, ksA, out n);
            KExpect(c, holder == kH && n == 1, $"allies skipped: StrongestHolder gave {holder?.Name} with {n}, expected {kH.Name} with 1");
            PutPair(kA, kX, 0, FactionRelationKind.Neutral);
            // The goal: with the weight made overwhelming, the ruler swears to take the towns back from X.
            float weight = Tuning.T.reclaimGoalWeight;
            int goals = Claims.StatGoals;
            try
            {
                Tuning.T.reclaimGoalWeight = 1e6f;
                Rulers.ChooseGoal(hComp, ksA);
            }
            finally
            {
                Tuning.T.reclaimGoalWeight = weight;
            }
            KExpect(c, ksA.goal == RulerGoalKind.Conquer && ksA.goalTargetId == kX.loadID, $"the ruler's goal is {ksA.goal} against {ksA.goalTargetId}, expected Conquer against {kX.loadID}");
            KExpect(c, Claims.StatGoals == goals + 1, $"goals counted +{Claims.StatGoals - goals}, expected +1");
            string label = "LW_RulerGoal_Reclaim".Translate(kX.Name).Resolve();
            KExpect(c, Rulers.GoalLabel(hComp, ksA) == label, $"the goal reads '{Rulers.GoalLabel(hComp, ksA)}', expected '{label}'");
            KSetting(false);
            string conquer = "LW_RulerGoal_Conquer".Translate(kX.Name).Resolve();
            KExpect(c, Rulers.GoalLabel(hComp, ksA) == conquer, $"off: the goal reads '{Rulers.GoalLabel(hComp, ksA)}', expected '{conquer}'");
            KSetting(true);
            // No claim at all: the goal draw is the same on and off, down to the draws.
            ReclaimReset();
            (RulerGoalKind goal, int target, object inner) Choose(bool on)
            {
                KSetting(on);
                ksA.goal = RulerGoalKind.Hold;
                Rand.PushState(99);
                try
                {
                    Rulers.ChooseGoal(hComp, ksA);
                    return (ksA.goal, ksA.goalTargetId, RandState());
                }
                finally
                {
                    Rand.PopState();
                }
            }
            var offPick = Choose(false);
            var onPick = Choose(true);
            KExpect(c, offPick.goal == onPick.goal && offPick.target == onPick.target, $"without claims the goal is {onPick.goal}/{onPick.target} on, {offPick.goal}/{offPick.target} off");
            KExpect(c, onPick.inner.Equals(offPick.inner), "without claims the goal draw used other draws on than off");
        }

        private static void K8Reclaimed()
        {
            const string c = "k8";
            Claim(kT, kA);
            Battle.TestForceCapture = true;
            kT.captiveNews = CaptiveNews.None;
            ChronicleEventDef reclaimedDef = LWChronicleDefOf.LW_SettlementReclaimed;
            // (a) the claimant's army takes the town: one reclaimed entry, theirs as founders.
            string defender = kH.Name;
            int last = LastEntryId(), captures = HistoryTotals.Captures, stat = Claims.StatReclaimed;
            float before = kT.garrison;
            try
            {
                kA.defeated = true;
                var refused = AuditFChecks.HostileBattle(kA, kF.Settlement, kT, 1e6f);
                KExpect(c, !refused.captured && kT.Settlement.Faction == kH && kT.garrison == before, "F3 defeated faction captured or drained target");
            }
            finally { kA.defeated = false; }
            BattleResult br = AuditFChecks.HostileBattle(kA, kF.Settlement, kT, 1e6f);
            KExpect(c, br.captured, "(a) the forced capture did not capture (the case cannot tell)");
            List<ChronicleEntry> rec = EntriesSince(last, reclaimedDef, kT);
            KExpect(c, rec.Count == 1 && EntriesSince(last, LWChronicleDefOf.LW_SettlementCaptured, kT).Count == 0, $"(a) {rec.Count} reclaimed and {EntriesSince(last, LWChronicleDefOf.LW_SettlementCaptured, kT).Count} captured entries, expected 1 and 0");
            string text = reclaimedDef.text.Formatted(kA.Name.Named("ATTACKER"), kT.Settlement.Label.Named("SETTLEMENT"), defender.Named("DEFENDER")).Resolve();
            KExpect(c, rec.Count == 1 && rec[0].text == text, $"(a) the entry reads '{(rec.Count == 1 ? rec[0].text : "none")}', expected '{text}'");
            KExpect(c, HistoryTotals.Captures == captures + 1 && Claims.StatReclaimed == stat + 1, $"(a) captures +{HistoryTotals.Captures - captures}, reclaimed +{Claims.StatReclaimed - stat}, expected +1 and +1");
            KExpect(c, kT.Settlement.Faction == kA && kT.originalFactionId == kA.loadID && kT.occupiedSinceTicks == -1 && !kT.Occupied && Claims.ClaimantOf(kT) == -1,
                $"(a) after the battle: owner {kT.Settlement.Faction?.Name}, origin {kT.originalFactionId}, occupiedSince {kT.occupiedSinceTicks}, occupied {kT.Occupied}, claimant {Claims.ClaimantOf(kT)}");
            if (rec.Count == 1)
            {
                KExpect(c, WorldDrawLayer_LWOverlayMarks.TryKindOf(rec[0], out BattleKind kind) && kind == BattleKind.Captured, "(a) the overlay does not read a reclaim as a capture");
            }
            KExpect(c, VisitorStories.StoryOf(hComp, kT.Settlement) == HomeStory.Sacked, "(a) visitors from a reclaimed town do not tell of a sack");
            Type builder = AccessTools.Inner(typeof(LegendsExport), "Builder");
            var places = (List<ChronicleEventDef>)AccessTools.Method(builder, "PlaceDefs").Invoke(null, null);
            KExpect(c, places.Contains(reclaimedDef), "(a) the Legends export does not list the reclaimed def as a place event");
            // Back to H.
            SettlementOps.Capture(kT.Settlement, kH);
            KRestoreTowns();
            Claim(kT, kA);
            // (b) off: an ordinary capture.
            KSetting(false);
            last = LastEntryId();
            stat = Claims.StatReclaimed;
            br = AuditFChecks.HostileBattle(kA, kF.Settlement, kT, 1e6f);
            KExpect(c, br.captured, "(b) the forced capture did not capture (the case cannot tell)");
            KExpect(c, EntriesSince(last, LWChronicleDefOf.LW_SettlementCaptured, kT).Count == 1 && EntriesSince(last, reclaimedDef, kT).Count == 0 && Claims.StatReclaimed == stat,
                $"(b) off: {EntriesSince(last, LWChronicleDefOf.LW_SettlementCaptured, kT).Count} captured, {EntriesSince(last, reclaimedDef, kT).Count} reclaimed entries, reclaimed +{Claims.StatReclaimed - stat}, expected 1, 0 and +0");
            KExpect(c, kT.originalFactionId == kA.loadID && kT.occupiedSinceTicks == -1, $"(b) off: origin {kT.originalFactionId}, occupiedSince {kT.occupiedSinceTicks}, expected {kA.loadID} and -1");
            SettlementOps.Capture(kT.Settlement, kH);
            KRestoreTowns();
            KSetting(true);
            Claim(kT, kA);
            // (c) a third party's army takes it: captured, and the claim stays (against X now).
            last = LastEntryId();
            br = AuditFChecks.HostileBattle(kX, kX1.Settlement, kT, 1e6f);
            KExpect(c, br.captured, "(c) the forced capture did not capture (the case cannot tell)");
            KExpect(c, EntriesSince(last, LWChronicleDefOf.LW_SettlementCaptured, kT).Count == 1 && EntriesSince(last, reclaimedDef, kT).Count == 0, "(c) a third party's capture was not an ordinary captured entry");
            KExpect(c, kT.originalFactionId == kA.loadID && Claims.ClaimantOf(kT) == kA.loadID && kT.occupiedSinceTicks == SimClock.Now,
                $"(c) origin {kT.originalFactionId}, claimant {Claims.ClaimantOf(kT)}, occupiedSince {kT.occupiedSinceTicks} (now {SimClock.Now}), expected the claim to stay and the town occupied from now");
        }

        private static void K9Lines()
        {
            const string c = "k9";
            Claim(kT, kA);
            Claim(kF2, kH);
            var rand = RandState();
            int tick = Claims.RebuiltTick, rebuilds = Claims.Rebuilds;
            string year1 = Claims.YearLine(hComp, 3), year2 = Claims.YearLine(hComp, 3), totals1 = Claims.TotalsLine(hComp), totals2 = Claims.TotalsLine(hComp);
            KExpect(c, year1 != null && year1 == year2 && totals1 != null && totals1 == totals2, "the history lines differ between two calls (or are missing)");
            KExpect(c, RandState().Equals(rand) && Claims.RebuiltTick == tick && Claims.Rebuilds == rebuilds, "a history line drew from Rand or rebuilt the cache");
            int direct = hComp.activeSettlements.Count(s => Claims.ClaimantOf(s) >= 0);
            KExpect(c, direct >= 2, $"the direct count of claimed towns is {direct}, expected at least the two the case made");
            KExpect(c, year1 != null && year1.Contains($"claimedTowns={direct}") && totals1 != null && totals1.Contains($"claimedTowns={direct}"), $"the lines do not carry claimedTowns={direct}: '{year1}' / '{totals1}'");
            KExpect(c, year1 != null && year1.Contains("reclaim year=3"), $"the yearly line is '{year1}'");
        }

        private static void K10Setting()
        {
            const string c = "k10";
            var off = (LivingWorldSettings)AccessTools.Field(typeof(LivingWorldMod), "Off").GetValue(null);
            KExpect(c, !off.reclaimWars, "the all-off settings have reclaimWars on");
            bool saved = PatchProcessor.ReadMethodBody(AccessTools.Method(typeof(LivingWorldSettings), "ExposeData")).Any(i => i.Value is string s && s == "reclaimWars");
            KExpect(c, saved, "LivingWorldSettings.ExposeData does not save 'reclaimWars'");
            Claim(kT, kA);
            KSetting(false);
            KExpect(c, Claims.ClaimantOf(kT) == -1, "ClaimantOf is not -1 with the setting off");
            KExpect(c, Claims.Count(kA, kH) == 0, "Count is not 0 with the setting off");
            KExpect(c, Claims.CountNow(hComp, kA, kH) == 0, "CountNow is not 0 with the setting off");
            KExpect(c, Claims.StrongestHolder(hComp, ksA, out int n) == null && n == 0, "StrongestHolder is not null with the setting off");
            KExpect(c, Diplomacy.ClaimDrift(ksA, kH) == 0f, "ClaimDrift is not 0 with the setting off");
            KExpect(c, Claims.CauseTown(kA, kH) == null, "CauseTown is not null with the setting off");
            KExpect(c, Claims.MetricsLine(hComp) == null, "MetricsLine is not null with the setting off");
            KSetting(true);
        }

        private static void K11HeldGuard()
        {
            const string c = "k11";
            // A live held record in this world: its town gives the old masters their count.
            TributaryRecord live = hComp.tributaries.FirstOrDefault(r => r.state == TributaryState.Held && !kStubs.Contains(r)
                && LivingWorldComponent.WorldObjectById(r.settlementId) is Settlement s && s.GetComponent<CompSettlementLife>() is CompSettlementLife l && l.Active && s.Faction?.loadID == r.clientFactionId);
            if (live == null) Log.Message("[LivingWorld:test] reclaim: k11 SKIP the live-record line (no held town in this world)");
            else
            {
                var town = (Settlement)LivingWorldComponent.WorldObjectById(live.settlementId);
                CompSettlementLife life = town.GetComponent<CompSettlementLife>();
                Faction old = hComp.FactionById(live.oldFactionId), client = hComp.FactionById(live.clientFactionId);
                Claims.Rebuild(hComp);
                if (old == null || client == null || !Claims.ValidClaimant(hComp, old, client)) Log.Message("[LivingWorld:test] reclaim: k11 SKIP the live-record line (its old masters cannot claim)");
                else
                {
                    int expected = hComp.activeSettlements.Count(t => t.Settlement.Faction == client && Claims.ClaimantOf(t) == old.loadID);
                    KExpect(c, Claims.ClaimantOf(life) == old.loadID && expected >= 1 && Claims.Count(old, client) == expected, $"the live held town's claim: claimant {Claims.ClaimantOf(life)} (expected {old.loadID}), count {Claims.Count(old, client)} (expected {expected})");
                }
            }
            // The guard, always: the record wins over the origin.
            kT.originalFactionId = kX.loadID;
            Stub(kT.Settlement.ID, kH, kA);
            Claims.Rebuild(hComp);
            KExpect(c, Claims.ClaimantOf(kT) == kA.loadID, $"a held town is claimed by {Claims.ClaimantOf(kT)}, expected its old masters {kA.loadID} (the record wins over the origin)");
            KExpect(c, Claims.Count(kA, kH) == 1 && Claims.Count(kX, kH) == 0, $"the held town counts {Claims.Count(kA, kH)} for the old masters and {Claims.Count(kX, kH)} for the founder, expected 1 and 0");
        }

        private static void K13ClientPair()
        {
            const string c = "k13";
            var rand = RandState();
            Stub(kT.Settlement.ID, kH, kA);
            Claims.Rebuild(hComp);
            ksH.warWeariness = 0f;
            ksA.warWeariness = 0.9f;
            KExpect(c, Claims.ClaimantOf(kT) == kA.loadID && Claims.Count(kA, kH) == 1, $"the held town's claimant is {Claims.ClaimantOf(kT)}, count {Claims.Count(kA, kH)}, expected {kA.loadID} and 1");
            KExpect(c, Diplomacy.AggressorOf(hComp, ksA, ksH, 1f) == ksA && Diplomacy.AggressorOf(hComp, ksH, ksA, 1f) == ksA, "the client (H) can be the aggressor against its old masters");
            string cause = Diplomacy.CauseFor(hComp, ksA, ksH, out bool reclaim);
            string expectedCause = "LW_WarCause_Reclaim".Translate(kT.Settlement.Label).Resolve();
            KExpect(c, reclaim && cause == expectedCause, $"the cause is '{cause}' (reclaim {reclaim}), expected '{expectedCause}'");
            float factor = Tuning.T.reclaimWarFactor;
            float ratio = Ratio(() => Diplomacy.WarChance(ksA, ksH, 1f));
            KExpect(c, Mathf.Abs(ratio / factor - 1f) < 1e-5f, $"the old masters' war chance against the client is {ratio:F4} times the other, expected {factor}");
            Stub(kF2.Settlement.ID, kA, kX);
            KExpect(c, Diplomacy.AggressorOf(hComp, ksA, ksH, 1f) == null, "two clients: someone is the aggressor");
            KExpect(c, RandState().Equals(rand), "the client pair's helpers drew from Rand");
        }

        // ---- k12: the daily rebuild, observed after the halfway reload ------------------------------------------------------------

        private static void ReclaimAfterReload()
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            kMarkTown = -1;
            if (comp.activeSettlements.Count == 0) comp.RebuildIndexes(seedMissing: false);
            foreach (CompSettlementLife t in comp.activeSettlements)
            {
                Faction owner = t.Settlement.Faction;
                if (!t.Active || !Diplomacy.Diplomatic(owner)) continue;
                Faction claimant = Find.FactionManager.AllFactionsListForReading.OrderBy(f => f.loadID).FirstOrDefault(f => Diplomacy.Diplomatic(f) && Claims.ValidClaimant(comp, f, owner));
                if (claimant == null) continue;
                kMarkTown = t.Settlement.ID;
                kMarkClaimant = claimant.loadID;
                kMarkOwner = owner.loadID;
                kMarkOrigin = t.originalFactionId;
                kMarkOccupied = t.occupiedSinceTicks;
                t.originalFactionId = claimant.loadID;
                kMarkTick = SimClock.Now;
                kMarkLines = reclaimMetricLines;
                return;
            }
            problems.Add("reclaim k12: no town and claimant to plant a claim on after the reload");
        }

        private static IEnumerable<string> ReclaimFinal()
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            var t = LivingWorldComponent.WorldObjectById(kMarkTown) as Settlement;
            CompSettlementLife life = t?.GetComponent<CompSettlementLife>();
            if (kMarkTown >= 0)
            {
                if (Claims.Active)
                {
                    var found = new List<string>();
                    if (Claims.Rebuilds < 1) found.Add($"the daily step never rebuilt the claims after the reload (Rebuilds {Claims.Rebuilds})");
                    if (Claims.RebuiltTick <= kMarkTick || Claims.RebuiltTick < SimClock.Now - GenDate.TicksPerDay) found.Add($"the claims were last rebuilt at {Claims.RebuiltTick}, planted at {kMarkTick}, now {SimClock.Now}");
                    if (reclaimMetricLines <= kMarkLines) found.Add("no reclaim metrics line was logged after the reload");
                    Faction c = comp.FactionById(kMarkClaimant), owner = comp.FactionById(kMarkOwner);
                    if (life != null && life.Active && t.Faction == owner && c != null)
                    {
                        if (Claims.Count(c, owner) < 1) found.Add($"the planted claim is not in the cache (count {Claims.Count(c, owner)})");
                    }
                    else Log.Message("[LivingWorld:test] reclaim k12: t changed hands, count not checked");
                    foreach (string f in found) yield return "reclaim k12: " + f;
                    reclaimCases++;
                }
                if (life != null)
                {
                    life.originalFactionId = kMarkOrigin;
                    life.occupiedSinceTicks = kMarkOccupied;
                }
            }
            Log.Message($"[LivingWorld:reclaim] cases={reclaimCases}/{ReclaimExpected}");
            if (reclaimSkipped) Log.Message("[LivingWorld:test] reclaim: the fixture was skipped (no pair in this world); the case tally is not judged");
            else if (reclaimCases != ReclaimExpected) yield return $"reclaim: {reclaimCases} cases ran to their end, expected {ReclaimExpected}";
        }
    }
}
