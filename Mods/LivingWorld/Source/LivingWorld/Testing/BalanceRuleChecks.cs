using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace LivingWorld.Testing
{
    /// <summary>
    /// Plan "balance": the three rules whose values must not move while their behaviour is proved.
    /// The new-world probe is self-cleaning. The halfway save carries an old born-enemy war record,
    /// a 285,000-silver treasury and a town fought yesterday; the reload hooks exercise those records.
    /// Nothing here enables BalanceCounters: that remains an explicit LIVINGWORLD_BALANCE=1 choice.
    /// </summary>
    public static class BalanceRuleChecks
    {
        private const int BalanceSeed = 0x42414c4e; // BALN
        private static readonly List<string> problems = new List<string>();
        private static readonly List<RelationSave> relations = new List<RelationSave>();
        private static readonly MethodInfo reconcile = typeof(Diplomacy).GetMethod("Reconcile", BindingFlags.Static | BindingFlags.NonPublic);
        private static readonly MethodInfo tryWarRequest = typeof(Demands).GetMethod("TryWarRequest", BindingFlags.Static | BindingFlags.NonPublic);
        private static readonly MethodInfo offerRansom = typeof(Prisoners).GetMethod("OfferRansom", BindingFlags.Static | BindingFlags.NonPublic);

        private static int bornA = -1, bornB = -1, bornWar = -1;
        private static string bornDefName;
        private static bool bornDefOriginal;
        private static float bornAWeariness, bornBWeariness;
        private static int courtFaction = -1, restTown = -1, restTick;
        private static int stagedFigure = -1, stagedBounty = -1, stagedPawn = -1;
        private static float courtOriginalTreasury;
        private static int restOriginalTick;
        private static HashSet<int> initialWarIds;
        private static readonly List<int> stagedArmsEntries = new List<int>();
        private static readonly HashSet<int> stagedArmsLedgerIds = new HashSet<int>();
        private static bool stagedArmsReady, stagedArmsListWasNull;
        private static float stagedArmsExpected, stagedArmsValue;
        private static int stagedArmsOrigin = -1, stagedArmsBuyer = -1, stagedArmsEnemy = -1;

        private sealed class RelationSave
        {
            public int faction, other, goodwill;
            public FactionRelationKind kind;
        }

        public static void Register()
        {
            if (AutoTest.Plan != "balance") return;
            AutoTest.OnBegin.Add(ProbeNewWorld);
            AutoTest.BeforeSave.Add(StageSave);
            AutoTest.AfterReload.Add(AfterReload);
            AutoTest.Checks.Add(Final);
        }

        private static void Expect(bool condition, string message)
        {
            if (!condition) problems.Add(message);
        }

        private static void Reconcile(LivingWorldComponent comp)
        {
            if (reconcile == null) throw new MissingMethodException(typeof(Diplomacy).FullName, "Reconcile");
            reconcile.Invoke(null, new object[] { comp });
        }

        private static void CaptureOne(Faction faction, Faction other)
        {
            if (faction == null || other == null) return;
            FactionRelation relation = faction.RelationWith(other, allowNull: true);
            if (relation == null || relations.Exists(x => x.faction == faction.loadID && x.other == other.loadID)) return;
            relations.Add(new RelationSave
            {
                faction = faction.loadID,
                other = other.loadID,
                goodwill = relation.baseGoodwill,
                kind = relation.kind,
            });
        }

        private static bool CanSet(Faction faction, Faction other) =>
            faction != null && other != null && faction.RelationWith(other, allowNull: true) != null
            && other.RelationWith(faction, allowNull: true) != null;

        private static bool SetOne(Faction faction, Faction other, int goodwill, FactionRelationKind kind)
        {
            if (faction == null || other == null) return false;
            FactionRelation relation = faction.RelationWith(other, allowNull: true);
            if (relation == null) return false;
            CaptureOne(faction, other);
            relation.baseGoodwill = goodwill;
            relation.kind = kind;
            return true;
        }

        private static bool SetPair(Faction a, Faction b, int goodwill, FactionRelationKind kind)
        {
            bool first = SetOne(a, b, goodwill, kind);
            bool second = SetOne(b, a, goodwill, kind);
            return first && second;
        }

        private static bool HasDeal(LivingWorldComponent comp, Faction a, Faction b) =>
            comp.hires.Exists(h => h.Active && ((h.hirerId == a.loadID && h.enemyId == b.loadID)
                || (h.hirerId == b.loadID && h.enemyId == a.loadID)))
            || comp.bounties.Exists(x => (x.posterId == a.loadID && x.factionId == b.loadID)
                || (x.posterId == b.loadID && x.factionId == a.loadID));

        private static bool SelectPair(LivingWorldComponent comp, out FactionState a, out FactionState b)
        {
            a = b = null;
            var states = comp.factionStates
                .Where(fs => fs.faction != null && Diplomacy.Diplomatic(fs.faction)
                    && !fs.faction.def.permanentEnemyToEveryoneExceptPlayer && fs != null
                    && fs.settlements.Any(s => s.Active && s.Settlement.Faction == fs.faction)
                    && (Faction.OfEmpire == null || fs.faction != Faction.OfEmpire))
                .OrderBy(fs => fs.faction.loadID).ToList();
            foreach (FactionState x in states)
                foreach (FactionState y in states)
                {
                    if (x == y || x.faction.def == y.faction.def) continue;
                    if (Diplomacy.ActiveWar(comp, x.faction, y.faction) != null || HasDeal(comp, x.faction, y.faction)
                        || ArmsTrade.LedgerFor(comp, x.faction, y.faction, create: false) != null) continue;
                    a = x;
                    b = y;
                    return true;
                }
            problems.Add("balance: no two ordinary factions with towns for the born-enemy fixture");
            return false;
        }

        /// <summary>Make a ordinary pair hostile by birth, retaining the original relations and state for cleanup.</summary>
        private static bool SetupBornPair(LivingWorldComponent comp, FactionState a, FactionState b)
        {
            Faction player = Faction.OfPlayer;
            if (!CanSet(a.faction, b.faction) || !CanSet(a.faction, player) || !CanSet(b.faction, player))
            {
                problems.Add("balance: the born-enemy fixture needs both directions of every relation");
                return false;
            }
            bornA = a.faction.loadID;
            bornB = b.faction.loadID;
            bornDefName = a.faction.def.defName;
            bornDefOriginal = a.faction.def.permanentEnemyToEveryoneExceptPlayer;
            bornAWeariness = a.warWeariness;
            bornBWeariness = b.warWeariness;
            CaptureOne(a.faction, b.faction);
            CaptureOne(b.faction, a.faction);
            CaptureOne(a.faction, player);
            CaptureOne(player, a.faction);
            CaptureOne(b.faction, player);
            CaptureOne(player, b.faction);
            // This is a fixture def mutation, not a balance-value change. It makes a and b born enemies
            // without manufacturing a war record; all of it is restored after the probe/reload checks.
            a.faction.def.permanentEnemyToEveryoneExceptPlayer = true;
            bool ab = SetPair(a.faction, b.faction, -100, FactionRelationKind.Hostile);
            bool ap = SetPair(a.faction, player, 0, FactionRelationKind.Neutral);
            bool bp = SetPair(b.faction, player, -100, FactionRelationKind.Hostile);
            if (ab && ap && bp && Diplomacy.BornEnemy(a.faction, b.faction) && a.faction.HostileTo(b.faction)) return true;
            problems.Add("balance: could not stage a hostile born-enemy pair");
            return false;
        }

        private static void RestoreRelations(LivingWorldComponent comp)
        {
            foreach (RelationSave saved in relations)
            {
                Faction faction = comp.FactionById(saved.faction);
                Faction other = comp.FactionById(saved.other);
                FactionRelation relation = faction?.RelationWith(other, allowNull: true);
                if (relation == null) continue;
                relation.baseGoodwill = saved.goodwill;
                relation.kind = saved.kind;
            }
            relations.Clear();
        }

        private static void RestoreBornState(LivingWorldComponent comp)
        {
            if (bornDefName != null)
            {
                FactionDef def = DefDatabase<FactionDef>.GetNamedSilentFail(bornDefName);
                if (def != null) def.permanentEnemyToEveryoneExceptPlayer = bornDefOriginal;
            }
            Faction a = comp.FactionById(bornA), b = comp.FactionById(bornB);
            FactionState sa = comp.ExistingStateFor(a), sb = comp.ExistingStateFor(b);
            if (sa != null) sa.warWeariness = bornAWeariness;
            if (sb != null) sb.warWeariness = bornBWeariness;
            FactionState court = comp.ExistingStateFor(comp.FactionById(courtFaction));
            if (court != null) court.treasury = courtOriginalTreasury;
            CompSettlementLife town = comp.activeSettlements.FirstOrDefault(s => s.Settlement.ID == restTown);
            if (town != null) town.lastFightTicks = restOriginalTick;
        }

        /// <summary>Check weariness without allowing income, upkeep or old grievances to obscure the result.</summary>
        private static void CheckWearinessFalls(LivingWorldComponent comp, FactionState state)
        {
            if (state == null) return;
            float oldWeariness = state.warWeariness, oldTreasury = state.treasury;
            var towns = state.settlements.ToList();
            var grievances = state.grievances.ToList();
            float[] amounts = grievances.Select(g => g.amount).ToArray();
            try
            {
                state.settlements.Clear();
                state.grievances.Clear();
                state.warWeariness = 0.5f;
                FactionEconomy.DailyStep(state, 1f);
                Expect(state.warWeariness < 0.5f, $"balance: peace weariness did not fall ({state.warWeariness:F3})");
            }
            finally
            {
                state.settlements.Clear();
                state.settlements.AddRange(towns);
                state.grievances.Clear();
                state.grievances.AddRange(grievances);
                for (int i = 0; i < amounts.Length; i++) state.grievances[i].amount = amounts[i];
                state.warWeariness = oldWeariness;
                state.treasury = oldTreasury;
            }
        }

        /// <summary>On the new world, reconcile an isolated pair: birth alone must not create a record or news.</summary>
        private static void ProbeNewWorld()
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            if (comp == null) { problems.Add("balance: no component on the new world"); return; }
            comp.RebuildIndexes(seedMissing: true);
            if (!SelectPair(comp, out FactionState a, out FactionState b)) return;
            if (!SetupBornPair(comp, a, b)) { RestoreRelations(comp); RestoreBornState(comp); return; }
            var wars = comp.wars.ToList();
            var living = comp.livingStates.ToList();
            bool seeded = comp.warsSeeded;
            try
            {
                comp.wars.Clear();
                comp.livingStates.Clear();
                comp.livingStates.Add(a);
                comp.livingStates.Add(b);
                int news = Find.LetterStack.LettersListForReading.Count;
                int deeds = comp.deeds.Count, legends = comp.legends.Count, chronicleCount = comp.chronicle.Count;
                Reconcile(comp);
                Expect(!comp.wars.Any(w => w.Active && w.Between(a.faction.loadID, b.faction.loadID)),
                    "balance: birth alone created a war record on the new world");
                Expect(Find.LetterStack.LettersListForReading.Count == news && comp.deeds.Count == deeds && comp.legends.Count == legends
                    && comp.chronicle.Count == chronicleCount, "balance: the new-world born-enemy reconciliation wrote news, chronicle or a legend");
                comp.wars.Clear();
                CheckWearinessFalls(comp, a);
            }
            catch (Exception e) { problems.Add("balance: new-world probe threw " + e.GetBaseException().Message); }
            finally
            {
                comp.wars.Clear();
                comp.wars.AddRange(wars);
                comp.livingStates.Clear();
                comp.livingStates.AddRange(living);
                comp.warsSeeded = seeded;
                RestoreRelations(comp);
                RestoreBornState(comp);
            }
        }

        /// <summary>Stage an open bounty before the save. The reload hook pays this record, not a newly invented one.</summary>
        private static bool StageBounty(LivingWorldComponent comp, FactionState a, FactionState b)
        {
            Pawn pawn = TestPeople.New(b.faction.RandomPawnKind(), b.faction);
            if (pawn == null || pawn.Dead || pawn.Discarded || b.faction.leader == pawn)
            {
                problems.Add("balance: could not make the staged bounty target");
                return false;
            }
            Find.WorldPawns.PassToWorld(pawn);
            CompSettlementLife town = comp.StateFor(b.faction)?.settlements.FirstOrDefault(s => s.Active);
            var figure = new Figure
            {
                id = comp.NextId(), role = FigureRole.Warlord, status = FigureStatus.Active, pawn = pawn,
                factionId = b.faction.loadID, homeId = town?.Settlement.ID ?? -1, homeName = town?.Settlement.Label,
                name = "Balance staged target",
            };
            comp.figures.Add(figure);
            Figures.ResetCache();
            int now = Find.TickManager.TicksGame;
            var bounty = new Bounty
            {
                id = comp.NextId(), figureId = figure.id, factionId = b.faction.loadID, homeId = figure.homeId,
                posterId = a.faction.loadID, reward = 150, postedTick = now, deadlineTick = now + GenDate.TicksPerDay,
                phase = BountyPhase.Open, name = figure.name, roleLabel = "Balance staged warlord",
                homeName = figure.homeName, posterName = a.faction.Name,
            };
            comp.bounties.Add(bounty);
            stagedFigure = figure.id;
            stagedBounty = bounty.id;
            stagedPawn = pawn.thingIDNumber;
            return true;
        }

        private static CompSettlementLife RaidRestTown(LivingWorldComponent comp)
        {
            foreach (CompSettlementLife town in comp.activeSettlements)
            {
                Faction owner = town.Settlement.Faction;
                if (!town.Active || owner == null || owner.IsPlayer || MilitaryAid.UnderSiege(town.Settlement)
                    || Tributaries.HeldFor(town.Settlement) != null) continue;
                foreach (FactionState candidate in comp.factionStates)
                {
                    Faction attacker = candidate.faction;
                    if (attacker == null || attacker == owner || attacker.defeated || attacker.IsPlayer
                        || !FactionState.IsSimulated(attacker) || attacker.def.permanentEnemy || Tributaries.IsClient(attacker)) continue;
                    foreach (CompSettlementLife source in candidate.settlements)
                    {
                        if (!source.Active || source.Settlement.Faction != attacker || source.Settlement == town.Settlement) continue;
                        if (Find.WorldGrid.ApproxDistanceInTiles(source.Settlement.Tile, town.Settlement.Tile) > Military.MaxRaidRange) continue;
                        if (Find.WorldReachability.CanReach(source.Settlement.Tile, town.Settlement.Tile)) return town;
                    }
                }
            }
            return null;
        }

        /// <summary>Stage the records that the save/reload half of the plan must actually round-trip.</summary>
        private static void StageSave()
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            if (comp == null) { problems.Add("balance: no component before the save"); return; }
            comp.RebuildIndexes(seedMissing: true);
            if (!SelectPair(comp, out FactionState a, out FactionState b)) return;
            if (!SetupBornPair(comp, a, b)) { RestoreRelations(comp); RestoreBornState(comp); return; }
            StageArmsDeals(comp, a.faction, b.faction);
            a.warWeariness = b.warWeariness = 0.5f;
            var old = new War
            {
                id = comp.NextId(), factionA = a.faction.loadID, factionB = b.faction.loadID,
                nameA = a.faction.Name, nameB = b.faction.Name, startTicks = SimClock.Now - GenDate.TicksPerDay,
                cause = "balance old born-enemy record", ended = false,
            };
            comp.wars.Add(old);
            bornWar = old.id;

            FactionState court = comp.factionStates.FirstOrDefault(fs => fs.faction != null && fs.faction != a.faction
                && fs.faction != b.faction && !fs.faction.IsPlayer) ?? a;
            courtFaction = court.faction.loadID;
            courtOriginalTreasury = court.treasury;
            court.treasury = 285000f;

            CompSettlementLife town = RaidRestTown(comp);
            if (town == null) problems.Add("balance: no active town for the raid-rest fixture");
            else
            {
                restTown = town.Settlement.ID;
                restOriginalTick = town.lastFightTicks;
                restTick = SimClock.Now - GenDate.TicksPerDay;
                town.lastFightTicks = restTick;
            }
            StageBounty(comp, a, b);
            Log.Message($"[LivingWorld:test] balance: staged born pair {a.faction.Name}/{b.faction.Name}, old war {bornWar}, court {court.Name} treasury 285000, town {town?.Settlement.Label ?? "?"}");
        }

        private static void AfterReload()
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            if (comp == null) { problems.Add("balance: no component after reload"); return; }
            try
            {
                comp.RebuildIndexes(seedMissing: false);
                initialWarIds = new HashSet<int>(comp.wars.Select(w => w.id));
                if (bornDefName != null)
                {
                    FactionDef def = DefDatabase<FactionDef>.GetNamedSilentFail(bornDefName);
                    if (def == null) problems.Add("balance: the staged faction def did not survive reload");
                    else def.permanentEnemyToEveryoneExceptPlayer = true;
                }
                Faction a = comp.FactionById(bornA), b = comp.FactionById(bornB);
                if (a == null || b == null)
                {
                    problems.Add("balance: the staged born-enemy factions did not survive reload");
                    return;
                }
                War old = comp.wars.FirstOrDefault(w => w.id == bornWar);
                if (old == null) problems.Add("balance: the old born-enemy war record did not survive reload");
                else TestOldBornEnemy(comp, a, b, old);
                TestBattleTick(comp, a, b);
                TestEmpireWar(comp);
                TestArms(comp, a, b);
                TestArmsDecay(comp, a, b);
                TestBothSidesArmed(comp, a, b);
                TestBornWarRequest(comp, a, b);
                TestEmpireBornRequest(comp);
                TestBrokeRansom(comp, b);
                TestBounty(comp, a, b);
                TestPirateBountyCandidate(comp);
                TestRaidRest(comp);
                TestCourt(comp);
            }
            catch (Exception e) { problems.Add("balance: reload checks threw " + e.GetBaseException().Message); }
            finally { Cleanup(comp); }
        }

        private static void TestOldBornEnemy(LivingWorldComponent comp, Faction a, Faction b, War old)
        {
            var wars = comp.wars.ToList();
            var living = comp.livingStates.ToList();
            bool seeded = comp.warsSeeded;
            var deeds = comp.deeds.ToList();
            var legends = comp.legends.ToList();
            var bounties = comp.bounties.ToList();
            ChronicleLog.State chronicle = comp.chronicle.Snapshot();
            try
            {
                comp.wars.Clear();
                comp.wars.Add(old);
                // Isolate the quiet-record case from the staged open deal; the deal is restored for payment below.
                comp.bounties.Clear();
                FactionState sa = comp.StateFor(a), sb = comp.StateFor(b);
                comp.livingStates.Clear();
                comp.livingStates.Add(sa);
                comp.livingStates.Add(sb);
                int news = Find.LetterStack.LettersListForReading.Count;
                int deedCount = comp.deeds.Count, legendCount = comp.legends.Count, chronicleCount = comp.chronicle.Count;
                Reconcile(comp);
                Expect(old.ended, "balance: the old born-enemy record did not end quietly");
                Expect(Find.LetterStack.LettersListForReading.Count == news && comp.deeds.Count == deedCount && comp.legends.Count == legendCount
                    && comp.chronicle.Count == chronicleCount, "balance: ending the old born-enemy record wrote news, chronicle or a legend");
                Expect(comp.wars.Contains(old), "balance: the ended record was not kept for the weariness check");
                CheckWearinessFalls(comp, sa);
            }
            catch (Exception e) { problems.Add("balance: old born-enemy record threw " + e.GetBaseException().Message); }
            finally
            {
                comp.wars.Clear();
                foreach (War w in wars) if (w.id != bornWar) comp.wars.Add(w);
                comp.livingStates.Clear();
                comp.livingStates.AddRange(living);
                comp.warsSeeded = seeded;
                comp.bounties.Clear(); comp.bounties.AddRange(bounties);
                comp.chronicle.Restore(chronicle);
                comp.deeds.Clear(); comp.deeds.AddRange(deeds);
                comp.legends.Clear(); comp.legends.AddRange(legends);
            }
        }

        /// <summary>Empire versus an ordinary people: declaration and peace still use the real war record.</summary>
        private static void TestEmpireWar(LivingWorldComponent comp)
        {
            Faction empire = Faction.OfEmpire;
            if (!ModsConfig.RoyaltyActive || empire == null)
            {
                Log.Message("[LivingWorld:test] balance: Empire ordinary-war check skipped (Royalty absent)");
                return;
            }
            Faction target = comp.factionStates.Select(fs => fs.faction)
                .Where(f => f != null && f != empire && !f.IsPlayer && !f.defeated && Diplomacy.Diplomatic(f)
                    && !Diplomacy.BornEnemy(empire, f) && CanSet(empire, f))
                .OrderBy(f => f.loadID).FirstOrDefault();
            if (target == null) { problems.Add("balance: no ordinary people for the Empire war check"); return; }
            if (!SetPair(empire, target, 0, FactionRelationKind.Neutral))
            {
                problems.Add("balance: could not set the Empire fixture relations");
                return;
            }
            var wars = comp.wars.ToList();
            var living = comp.livingStates.ToList();
            ChronicleLog.State chronicle = comp.chronicle.Snapshot();
            try
            {
                comp.wars.Clear();
                comp.livingStates.Clear();
                Rand.PushState(BalanceSeed + 1);
                War war;
                try { war = Diplomacy.DeclareWar(comp, empire, target, "balance ordinary Empire war"); }
                finally { Rand.PopState(); }
                Expect(war != null && war.Active && comp.wars.Contains(war), "balance: Empire could not declare an ordinary war");
                if (war != null)
                {
                    Diplomacy.MakePeace(comp, empire, target, war);
                    Expect(!war.Active && Diplomacy.ActiveWar(comp, empire, target) == null,
                        "balance: Empire could not end the ordinary war");
                }
                // The side that asks for peace after losing pays, and the entry names it.
                FactionState loser = comp.StateFor(target), winner = comp.StateFor(empire);
                (float, float) treasuries = (loser.treasury, winner.treasury);
                try
                {
                    loser.treasury = 4000f;
                    comp.wars.Clear();
                    var lost = new War { factionA = empire.loadID, factionB = target.loadID, score = 400f };
                    comp.wars.Add(lost);
                    Diplomacy.MakePeace(comp, target, empire, lost);
                    string told = comp.chronicle.entries.LastOrDefault(e => e.def == LWChronicleDefOf.LW_PeaceMade)?.text?.StripTags() ?? "";
                    Expect(told.Contains($"{target.Name} paid 1000 silver in tribute."), "balance: the tribute of a lost war reads: " + told);
                }
                finally { (loser.treasury, winner.treasury) = treasuries; }
            }
            catch (Exception e) { problems.Add("balance: Empire war threw " + e.GetBaseException().Message); }
            finally
            {
                comp.wars.Clear(); comp.wars.AddRange(wars);
                comp.livingStates.Clear(); comp.livingStates.AddRange(living);
                comp.chronicle.Restore(chronicle);
            }
        }

        /// <summary>Two real deals before the halfway save: the pair ledger, not a transient war, carries their total.</summary>
        private static bool StageArmsDeals(LivingWorldComponent comp, Faction a, Faction b)
        {
            stagedArmsReady = false;
            stagedArmsListWasNull = false;
            stagedArmsEntries.Clear();
            stagedArmsLedgerIds.Clear();
            stagedArmsOrigin = stagedArmsBuyer = stagedArmsEnemy = -1;
            stagedArmsExpected = stagedArmsValue = 0f;
            CompSettlementLife origin = comp.ExistingStateFor(a)?.settlements.FirstOrDefault(s => s.Active && s.Settlement.Faction == a);
            if (origin == null) { problems.Add("balance: no buyer town for the staged arms deals"); return false; }
            if (Tuning.T.armsChronicleThresholds == null || Tuning.T.armsChronicleThresholds.Count == 0)
            {
                problems.Add("balance: no arms chronicle threshold for the staged deals");
                return false;
            }
            FactionState sa = comp.ExistingStateFor(a), sb = comp.ExistingStateFor(b);
            if (sa == null || sb == null) { problems.Add("balance: the staged arms pair has no faction states"); return false; }
            var states = comp.factionStates.ToList();
            var wars = comp.wars.ToList();
            List<ArmsPairLedger> originalLedger = comp.lw_armsDeals;
            var stagedLedger = new List<ArmsPairLedger>();
            var oldEntries = new HashSet<int>(comp.chronicle.entries.Where(e => e != null).Select(e => e.id));
            bool oldSetting = LivingWorldMod.Stored.armsTrade;
            float oldSupply = origin.armsSupplied;
            int oldOwner = origin.armsFactionId;
            bool ready = false;
            comp.lw_armsDeals = stagedLedger;
            try
            {
                // Only this pair can qualify: no saved war and no third faction can add another ledger row.
                comp.factionStates.Clear(); comp.factionStates.Add(sa); comp.factionStates.Add(sb);
                comp.wars.Clear();
                LivingWorldMod.Stored.armsTrade = true;
                origin.armsSupplied = 0f;
                origin.armsFactionId = -1;
                float threshold = Tuning.T.armsChronicleThresholds[0];
                float value = Mathf.Max(Tuning.T.armsMinValue, threshold * 0.6f);
                if (value * 2f < threshold) value = threshold;
                stagedArmsValue = value;
                var moves = new List<(CommodityDef, float, float)> { (LWDefOf.LW_Weapons, value, 0f) };
                for (int i = 0; i < 2; i++) ArmsTrade.Notify_Deal(origin, a, moves, negotiator: null);
                ArmsPairLedger ledger = ArmsTrade.LedgerFor(comp, a, b, create: false);
                if (ledger == null) { problems.Add("balance: the staged born-enemy deals left no pair ledger"); return false; }
                stagedArmsExpected = ledger.armsA + ledger.armsB;
                stagedArmsOrigin = origin.Settlement.ID;
                stagedArmsBuyer = a.loadID;
                stagedArmsEnemy = b.loadID;
                foreach (ArmsPairLedger d in stagedLedger) if (d != null) stagedArmsLedgerIds.Add(d.chronicleId);
                foreach (ChronicleEntry e in comp.chronicle.entries)
                    if (!oldEntries.Contains(e.id) && e.defName == "LW_ColonyArmedSide"
                        && (e.factionA == a.loadID && e.factionB == b.loadID || e.factionA == b.loadID && e.factionB == a.loadID))
                        stagedArmsEntries.Add(e.id);
                stagedArmsListWasNull = originalLedger == null;
                stagedArmsReady = ready = true;
                return true;
            }
            catch (Exception e) { problems.Add("balance: staging arms deals threw " + e.GetBaseException().Message); return false; }
            finally
            {
                LivingWorldMod.Stored.armsTrade = oldSetting;
                origin.armsSupplied = oldSupply;
                origin.armsFactionId = oldOwner;
                comp.factionStates.Clear(); comp.factionStates.AddRange(states);
                comp.wars.Clear(); comp.wars.AddRange(wars);
                if (ready)
                {
                    // Keep pre-existing rows untouched; only the new pair rows are identifiable after reload.
                    comp.lw_armsDeals = (originalLedger ?? new List<ArmsPairLedger>()).Concat(stagedLedger).ToList();
                }
                else
                {
                    comp.lw_armsDeals = originalLedger;
                    comp.chronicle.RemoveEntries(comp.chronicle.entries.Where(e => !oldEntries.Contains(e.id)).Select(e => e.id).ToList());
                    stagedArmsEntries.Clear(); stagedArmsLedgerIds.Clear(); stagedArmsReady = false;
                }
            }
        }

        /// <summary>A realResolve call must write the town's fight tick, not merely the raid chooser's rest rule.</summary>
        private static void TestBattleTick(LivingWorldComponent comp, Faction a, Faction b)
        {
            if (Tuning.Inert) return;
            CompSettlementLife target = comp.ExistingStateFor(b)?.settlements.FirstOrDefault(s =>
                s.Active && s.Settlement.Faction == b && Military.CanAttack(a, s) && Tributaries.HeldFor(s.Settlement) == null);
            if (target == null) { problems.Add("balance: no real battle target for the staged born pair"); return; }
            FactionState fa = comp.ExistingStateFor(a), fd = comp.ExistingStateFor(b);
            var wars = comp.wars.ToList();
            ChronicleLog.State chronicle = comp.chronicle.Snapshot();
            int oldTick = target.lastFightTicks;
            float oldGarrison = target.garrison;
            float oldA = fa?.warWeariness ?? 0f, oldB = fd?.warWeariness ?? 0f;
            int oldBattles = HistoryTotals.Battles, oldEmpire = HistoryTotals.BattlesEmpire, oldGuard = Abroad.StatGuardBattles;
            bool oldNoFall = Battle.TestNoFall, oldForce = Battle.TestForceCapture;
            int? oldFall = Battle.TestFall;
            var parties = WorldParty.All.Select(p => (party: p, state: p.lw_abroadBattle)).ToList();
            try
            {
                comp.wars.Clear(); // no war score or ending can obscure the tick write
                target.lastFightTicks = FactionState.Never;
                Battle.TestNoFall = true; Battle.TestForceCapture = false; Battle.TestFall = null;
                Rand.PushState(BalanceSeed + 2);
                try { Battle.Resolve(a, null, target, 0f); }
                finally { Rand.PopState(); }
                Expect(target.lastFightTicks == SimClock.Now, "balance: Battle.Resolve did not write lastFightTicks");
            }
            catch (Exception e) { problems.Add("balance: Battle.Resolve check threw " + e.GetBaseException().Message); }
            finally
            {
                target.lastFightTicks = oldTick;
                target.garrison = oldGarrison;
                if (fa != null) fa.warWeariness = oldA;
                if (fd != null) fd.warWeariness = oldB;
                HistoryTotals.Battles = oldBattles; HistoryTotals.BattlesEmpire = oldEmpire; Abroad.StatGuardBattles = oldGuard;
                foreach (var p in parties) p.party.lw_abroadBattle = p.state;
                Battle.TestNoFall = oldNoFall; Battle.TestForceCapture = oldForce; Battle.TestFall = oldFall;
                comp.wars.Clear(); comp.wars.AddRange(wars);
                comp.chronicle.Restore(chronicle);
            }
        }

        private static void TestArms(LivingWorldComponent comp, Faction a, Faction b)
        {
            if (!stagedArmsReady) { problems.Add("balance: the two staged arms deals did not survive the save"); return; }
            Expect(stagedArmsBuyer == a.loadID && stagedArmsEnemy == b.loadID,
                "balance: the staged arms pair identity changed across reload");
            ArmsPairLedger ledger = ArmsTrade.LedgerFor(comp, a, b, create: false);
            Expect(ledger != null, "balance: the pair ledger did not survive reload");
            if (ledger != null)
            {
                float total = ledger.armsA + ledger.armsB;
                Expect(Mathf.Abs(total - stagedArmsExpected) < 0.01f,
                    $"balance: the pair ledger total was {total:F1}, expected {stagedArmsExpected:F1} after two deals");
                Expect(ledger.armsNotedA + ledger.armsNotedB > 0, "balance: cumulative deals never crossed a chronicle threshold");
            }
            Expect(stagedArmsExpected > stagedArmsValue, "balance: the second deal did not add to the first");
            Expect(stagedArmsEntries.Count > 0, "balance: the staged deals wrote no threshold entry");
            CompSettlementLife origin = comp.activeSettlements.FirstOrDefault(s => s.Settlement.ID == stagedArmsOrigin);
            if (origin == null) problems.Add("balance: the staged armed town did not survive reload");
            else
            {
                int wars = comp.wars.Count;
                string tooltip = ArmsTrade.TooltipLines(origin, a, LWDefOf.LW_Weapons);
                Expect(tooltip != null && tooltip.Contains(b.Name), "balance: the arms tooltip did not name the staged enemy");
                if (tooltip != null)
                    foreach (FactionState fs in comp.factionStates)
                        if (fs.faction?.def?.permanentEnemy == true && !string.IsNullOrEmpty(fs.faction.Name))
                            Expect(!tooltip.Contains(fs.faction.Name), "balance: the arms tooltip named a pirate instead of the staged enemy");
                Expect(comp.wars.Count == wars, "balance: reading the arms tooltip entered a transient war");
            }
            foreach (int id in stagedArmsEntries)
            {
                ChronicleEntry entry = comp.chronicle.Get(id);
                Expect(entry != null, $"balance: staged arms entry {id} did not survive reload");
                if (entry == null) continue;
                bool pair = entry.factionA == a.loadID && entry.factionB == b.loadID
                    || entry.factionA == b.loadID && entry.factionB == a.loadID;
                Expect(entry.defName == "LW_ColonyArmedSide" && pair && entry.text.Contains(b.Name),
                    "balance: the arms entry did not name the staged enemy");
                foreach (FactionState fs in comp.factionStates)
                    if (fs.faction?.def?.permanentEnemy == true && !string.IsNullOrEmpty(fs.faction.Name))
                        Expect(!entry.text.Contains(fs.faction.Name), "balance: the arms entry named a pirate instead of the staged enemy");
            }
        }

        private static void TestArmsDecay(LivingWorldComponent comp, Faction a, Faction b)
        {
            if (!stagedArmsReady) return;
            CompSettlementLife origin = comp.activeSettlements.FirstOrDefault(s => s.Settlement.ID == stagedArmsOrigin);
            FactionState sa = comp.ExistingStateFor(a), sb = comp.ExistingStateFor(b);
            if (origin == null || sa == null || sb == null)
            {
                problems.Add("balance: the staged armed town or pair state did not survive reload");
                return;
            }
            var states = comp.factionStates.ToList();
            var wars = comp.wars.ToList();
            var towns = comp.activeSettlements.ToList();
            float oldSupply = origin.armsSupplied;
            int oldOwner = origin.armsFactionId;
            bool oldSetting = LivingWorldMod.Stored.armsTrade;
            try
            {
                comp.factionStates.Clear(); comp.factionStates.Add(sa); comp.factionStates.Add(sb);
                comp.wars.Clear();
                comp.activeSettlements.Clear(); comp.activeSettlements.Add(origin);
                LivingWorldMod.Stored.armsTrade = true;
                origin.armsSupplied = 1000f;
                origin.armsFactionId = a.loadID;
                float expected = 1000f * 0.98f;
                ArmsTrade.DailyStep(comp, 1f);
                Expect(Mathf.Abs(origin.armsSupplied - expected) < 0.01f,
                    $"balance: armed born-enemy supply kept {origin.armsSupplied:F2}, expected {expected:F2}");
            }
            catch (Exception e) { problems.Add("balance: arms daily step threw " + e.GetBaseException().Message); }
            finally
            {
                comp.activeSettlements.Clear(); comp.activeSettlements.AddRange(towns);
                comp.factionStates.Clear(); comp.factionStates.AddRange(states);
                comp.wars.Clear(); comp.wars.AddRange(wars);
                origin.armsSupplied = oldSupply; origin.armsFactionId = oldOwner;
                LivingWorldMod.Stored.armsTrade = oldSetting;
            }
        }

        private static void TestBothSidesArmed(LivingWorldComponent comp, Faction a, Faction b)
        {
            if (!stagedArmsReady || SimClock.InHistory || Tuning.Inert) return;
            ArmsPairLedger ledger = ArmsTrade.LedgerFor(comp, a, b, create: false);
            FactionState sa = comp.ExistingStateFor(a), sb = comp.ExistingStateFor(b);
            CompSettlementLife originA = comp.activeSettlements.FirstOrDefault(s => s.Settlement.ID == stagedArmsOrigin);
            CompSettlementLife originB = sb?.settlements.FirstOrDefault(s => s.Active && s.Settlement.Faction == b);
            if (ledger == null || sa == null || sb == null || originA == null || originB == null)
            {
                problems.Add("balance: the both-sides fixture needs both armed towns and the pair ledger");
                return;
            }
            var states = comp.factionStates.ToList();
            var wars = comp.wars.ToList();
            List<ArmsPairLedger> oldLedgers = comp.lw_armsDeals;
            float oldSupplyA = originA.armsSupplied, oldSupplyB = originB.armsSupplied;
            int oldOwnerA = originA.armsFactionId, oldOwnerB = originB.armsFactionId;
            float oldArmsA = ledger.armsA, oldArmsB = ledger.armsB;
            int oldNotedA = ledger.armsNotedA, oldNotedB = ledger.armsNotedB, oldLastTick = ledger.lastTick;
            bool oldArmsBoth = ledger.armsBoth, oldSetting = LivingWorldMod.Stored.armsTrade;
            var oldEntryIds = new HashSet<int>(comp.chronicle.entries.Where(e => e != null).Select(e => e.id));
            var deeds = comp.deeds.ToList();
            var legends = comp.legends.ToList();
            ChronicleLog.State chronicle = comp.chronicle.Snapshot();
            var letters = Find.LetterStack.LettersListForReading.OfType<Letter>().ToList();
            List<IArchivable> archive = Find.Archive?.ArchivablesListForReading?.ToList();
            var savedRelations = new List<RelationSave>();
            void Capture(Faction faction, Faction other)
            {
                if (faction == null || other == null
                    || savedRelations.Exists(x => x.faction == faction.loadID && x.other == other.loadID)) return;
                FactionRelation relation = faction.RelationWith(other, allowNull: true);
                if (relation == null) return;
                savedRelations.Add(new RelationSave
                {
                    faction = faction.loadID, other = other.loadID,
                    goodwill = relation.baseGoodwill, kind = relation.kind,
                });
            }
            bool Set(Faction faction, Faction other, int goodwill, FactionRelationKind kind)
            {
                FactionRelation relation = faction?.RelationWith(other, allowNull: true);
                if (relation == null) return false;
                Capture(faction, other);
                relation.baseGoodwill = goodwill;
                relation.kind = kind;
                return true;
            }
            try
            {
                Capture(a, Faction.OfPlayer); Capture(Faction.OfPlayer, a);
                Capture(b, Faction.OfPlayer); Capture(Faction.OfPlayer, b);
                comp.factionStates.Clear(); comp.factionStates.Add(sa); comp.factionStates.Add(sb);
                comp.wars.Clear();
                comp.lw_armsDeals = new List<ArmsPairLedger> { ledger };
                ledger.armsA = ledger.armsB = 0f;
                ledger.armsNotedA = ledger.armsNotedB = 0;
                ledger.armsBoth = false;
                LivingWorldMod.Stored.armsTrade = true;
                float value = Mathf.Max(Tuning.T.armsMinValue, Tuning.T.armsBothSidesMin);
                var moves = new List<(CommodityDef, float, float)> { (LWDefOf.LW_Weapons, value, 0f) };
                ArmsTrade.Notify_Deal(originA, a, moves, negotiator: null);
                // The second buyer must be eligible; its enemy is made hostile to the colony so no goodwill pass is needed.
                bool relationsOk = Set(a, Faction.OfPlayer, -100, FactionRelationKind.Hostile);
                relationsOk &= Set(Faction.OfPlayer, a, -100, FactionRelationKind.Hostile);
                relationsOk &= Set(b, Faction.OfPlayer, 0, FactionRelationKind.Neutral);
                relationsOk &= Set(Faction.OfPlayer, b, 0, FactionRelationKind.Neutral);
                Expect(relationsOk, "balance: could not set the both-sides fixture relations");
                if (!relationsOk) return;
                ArmsTrade.Notify_Deal(originB, b, moves, negotiator: null);
                int noted = comp.chronicle.entries.Count(e => e != null && e.defName == "LW_ColonyArmedBothSides"
                    && !oldEntryIds.Contains(e.id));
                Expect(ledger.armsA >= Tuning.T.armsBothSidesMin && ledger.armsB >= Tuning.T.armsBothSidesMin,
                    "balance: the both-sides fixture did not arm both sides");
                Expect(ledger.armsBoth, "balance: both sides armed was not recorded in the pair ledger");
                Expect(noted == 1, $"balance: both sides armed produced {noted} chronicle notes instead of one");
            }
            catch (Exception e) { problems.Add("balance: both-sides arms check threw " + e.GetBaseException().Message); }
            finally
            {
                foreach (RelationSave saved in savedRelations)
                {
                    Faction faction = comp.FactionById(saved.faction), other = comp.FactionById(saved.other);
                    FactionRelation relation = faction?.RelationWith(other, allowNull: true);
                    if (relation == null) continue;
                    relation.baseGoodwill = saved.goodwill;
                    relation.kind = saved.kind;
                }
                foreach (Letter letter in Find.LetterStack.LettersListForReading.OfType<Letter>().ToList())
                    if (!letters.Contains(letter)) Find.LetterStack.RemoveLetter(letter);
                if (Find.Archive != null && archive != null)
                    foreach (IArchivable archivable in Find.Archive.ArchivablesListForReading.Where(x => !archive.Contains(x)).ToList())
                        Find.Archive.Remove(archivable);
                comp.chronicle.Restore(chronicle);
                comp.deeds.Clear(); comp.deeds.AddRange(deeds);
                comp.legends.Clear(); comp.legends.AddRange(legends);
                comp.factionStates.Clear(); comp.factionStates.AddRange(states);
                comp.wars.Clear(); comp.wars.AddRange(wars);
                comp.lw_armsDeals = oldLedgers;
                ledger.armsA = oldArmsA; ledger.armsB = oldArmsB;
                ledger.armsNotedA = oldNotedA; ledger.armsNotedB = oldNotedB;
                ledger.armsBoth = oldArmsBoth; ledger.lastTick = oldLastTick;
                originA.armsSupplied = oldSupplyA; originA.armsFactionId = oldOwnerA;
                originB.armsSupplied = oldSupplyB; originB.armsFactionId = oldOwnerB;
                LivingWorldMod.Stored.armsTrade = oldSetting;
            }
        }

        private static void TestBrokeRansom(LivingWorldComponent comp, Faction b)
        {
            if (stagedFigure < 0 || stagedPawn < 0) return;
            Figure figure = comp.figures.FirstOrDefault(x => x.id == stagedFigure);
            Pawn pawn = figure?.pawn ?? Find.WorldPawns.AllPawnsAliveOrDead.FirstOrDefault(p => p.thingIDNumber == stagedPawn);
            FactionState state = comp.ExistingStateFor(b);
            if (offerRansom == null || figure == null || pawn == null || state == null)
            {
                problems.Add("balance: the broke-people ransom fixture did not survive reload");
                return;
            }
            var record = new PrisonerRecord
            {
                pawn = pawn, factionId = b.loadID, homeId = figure.homeId, homeName = figure.homeName,
                name = figure.name, capturedTick = Find.TickManager.TicksGame, offered = false, lw_kind = HostageKind.None,
            };
            float oldTreasury = state.treasury;
            try
            {
                state.treasury = 0f;
                offerRansom.Invoke(null, new object[] { comp, record, b });
                Expect(!record.offered, "balance: a broke people's ransom offer was marked offered");
                Expect(Prisoners.RansomFor(comp, record, b) == 0, "balance: a broke people's ransom was not zero");
            }
            catch (Exception e) { problems.Add("balance: broke-people ransom check threw " + e.GetBaseException().Message); }
            finally { state.treasury = oldTreasury; }
        }

        private static void TestPirateBountyCandidate(LivingWorldComponent comp)
        {
            Map home = Neighbourhood.Home;
            if (home == null) { problems.Add("balance: no home map for the pirate bounty candidate check"); return; }
            float radius = Neighbourhood.Radius(home.Tile, Tuning.T.bountyRange);
            bool Near(CompSettlementLife s, Faction f) => s.Active && s.Settlement.Faction == f && s.Settlement.Spawned
                && s.Settlement.Tile.Valid && s.Settlement.Tile.Layer == home.Tile.Layer
                && Find.WorldGrid.ApproxDistanceInTiles(home.Tile, s.Settlement.Tile) <= radius;
            FactionState state = comp.factionStates.FirstOrDefault(fs => fs.faction != null && fs.faction.def.permanentEnemy
                && !fs.faction.defeated && fs.faction.HostileTo(Faction.OfPlayer) && FactionState.IsSimulated(fs.faction)
                && fs.settlements.Any(s => Near(s, fs.faction)));
            if (state == null)
            {
                Log.Message("[LivingWorld:test] balance: pirate bounty candidate check skipped (no reachable pirate warlord home)");
                return;
            }
            CompSettlementLife town = state.settlements.FirstOrDefault(s => Near(s, state.faction));
            if (town == null) { problems.Add("balance: the pirate warlord home disappeared"); return; }
            Pawn pawn = null;
            Figure figure = null;
            try
            {
                pawn = TestPeople.New(state.faction.RandomPawnKind(), state.faction);
                if (pawn == null || pawn.Dead || pawn.Discarded || state.faction.leader == pawn)
                {
                    problems.Add("balance: could not make the pirate warlord fixture");
                    return;
                }
                Find.WorldPawns.PassToWorld(pawn);
                figure = new Figure
                {
                    id = comp.NextId(), role = FigureRole.Warlord, status = FigureStatus.Active, pawn = pawn,
                    factionId = state.faction.loadID, homeId = town.Settlement.ID, homeName = town.Settlement.Label,
                    name = "Balance pirate target",
                };
                comp.figures.Add(figure);
                Figures.ResetCache();
                var candidates = Bounties.Candidates(comp, home);
                Expect(!candidates.Any(c => c.target == figure), "balance: a pirate warlord was among Bounties.Candidates");
            }
            catch (Exception e) { problems.Add("balance: pirate bounty candidate check threw " + e.GetBaseException().Message); }
            finally
            {
                if (figure != null) comp.figures.Remove(figure);
                if (pawn != null && !pawn.Destroyed && !pawn.Discarded)
                {
                    if (Find.WorldPawns.Contains(pawn)) Find.WorldPawns.RemoveAndDiscardPawnViaGC(pawn);
                    else pawn.Destroy();
                }
                Figures.ResetCache();
            }
        }

        private static void TestBornWarRequest(LivingWorldComponent comp, Faction a, Faction b) =>
            CheckWarRequest(comp, a, b, "born-enemy", required: true);

        /// <summary>With Royalty, use an actual Empire faction and one of its born enemies, not a fabricated def.</summary>
        private static void TestEmpireBornRequest(LivingWorldComponent comp)
        {
            if (!ModsConfig.RoyaltyActive)
            {
                Log.Message("[LivingWorld:test] balance: Empire born-enemy request skipped (Royalty absent)");
                return;
            }
            Faction empire = Faction.OfEmpire;
            if (empire == null || !Diplomacy.Diplomatic(empire))
            {
                problems.Add("balance: the real Empire is unavailable for the born-enemy request");
                return;
            }
            Faction target = comp.factionStates.Select(fs => fs.faction)
                .Where(f => f != null && f != empire && !f.IsPlayer && !f.defeated && Diplomacy.Diplomatic(f)
                    && Diplomacy.BornEnemy(empire, f) && CanSet(empire, f)
                    && Find.WorldObjects.Settlements.Any(s => s.Faction == f && SettlementOps.CanFall(s)))
                .OrderBy(f => f.loadID).FirstOrDefault();
            if (target == null) { problems.Add("balance: no real Empire born-enemy pair with a fallable town"); return; }
            CheckWarRequest(comp, empire, target, "Empire born-enemy", required: true);
        }

        /// <summary>Invoke the real request search with only the requested pair available; restore every fixture input.</summary>
        private static void CheckWarRequest(LivingWorldComponent comp, Faction asker, Faction enemy, string label, bool required)
        {
            Map home = Neighbourhood.Home;
            FactionState sa = comp.ExistingStateFor(asker), sb = comp.ExistingStateFor(enemy);
            Settlement target = Find.WorldObjects.Settlements.FirstOrDefault(s => s.Faction == enemy && SettlementOps.CanFall(s));
            if (home == null || sa == null || sb == null || target == null || asker == enemy || tryWarRequest == null)
            {
                if (required) problems.Add($"balance: could not stage the {label} request fixture");
                else Log.Message($"[LivingWorld:test] balance: {label} request skipped");
                return;
            }
            var states = comp.factionStates.ToList();
            var wars = comp.wars.ToList();
            var requests = comp.warRequests.ToList();
            var savedRelations = new List<RelationSave>();
            void Capture(Faction faction, Faction other)
            {
                if (faction == null || other == null
                    || savedRelations.Exists(x => x.faction == faction.loadID && x.other == other.loadID)) return;
                FactionRelation relation = faction.RelationWith(other, allowNull: true);
                if (relation == null) return;
                savedRelations.Add(new RelationSave
                {
                    faction = faction.loadID, other = other.loadID,
                    goodwill = relation.baseGoodwill, kind = relation.kind,
                });
            }
            bool SetRequest(Faction faction, Faction other, int goodwill, FactionRelationKind kind)
            {
                FactionRelation relation = faction?.RelationWith(other, allowNull: true);
                if (relation == null) return false;
                Capture(faction, other);
                relation.baseGoodwill = goodwill;
                relation.kind = kind;
                return true;
            }
            bool SetRequestPair(Faction a, Faction b, int goodwill, FactionRelationKind kind)
            {
                bool first = SetRequest(a, b, goodwill, kind);
                bool second = SetRequest(b, a, goodwill, kind);
                return first && second;
            }
            var letters = Find.LetterStack.LettersListForReading.OfType<Letter>().ToList();
            List<IArchivable> archive = Find.Archive?.ArchivablesListForReading?.ToList();
            float? oldRange = Demands.TestRange;
            int oldLastRequest = comp.lastWarRequestTick;
            ChronicleLog.State chronicle = comp.chronicle.Snapshot();
            try
            {
                comp.factionStates.Clear(); comp.factionStates.Add(sa); comp.factionStates.Add(sb);
                comp.wars.Clear();
                comp.warRequests.Clear();
                bool relationsOk = SetRequestPair(asker, Faction.OfPlayer, 40, FactionRelationKind.Neutral);
                relationsOk &= SetRequestPair(enemy, Faction.OfPlayer, -100, FactionRelationKind.Hostile);
                relationsOk &= SetRequestPair(asker, enemy, -100, FactionRelationKind.Hostile);
                if (!relationsOk)
                {
                    if (required) problems.Add($"balance: could not set the {label} request relations");
                    return;
                }
                Demands.TestRange = float.MaxValue;
                tryWarRequest.Invoke(null, new object[] { comp, home, Find.TickManager.TicksGame });
                Expect(comp.warRequests.Count == 1, $"balance: the {label} pair produced {comp.warRequests.Count} requests instead of one");
                WarRequest request = comp.warRequests.FirstOrDefault();
                if (request != null)
                {
                    Expect(request.askerId == asker.loadID && request.enemyId == enemy.loadID,
                        $"balance: the {label} request named the wrong peoples");
                    Expect(LivingWorldComponent.WorldObjectById(request.targetId) is Settlement town && town.Faction == enemy,
                        $"balance: the {label} request targeted the wrong town");
                }
            }
            catch (Exception e) { problems.Add($"balance: {label} request threw " + e.GetBaseException().Message); }
            finally
            {
                comp.factionStates.Clear(); comp.factionStates.AddRange(states);
                comp.wars.Clear(); comp.wars.AddRange(wars);
                comp.warRequests.Clear(); comp.warRequests.AddRange(requests);
                Demands.TestRange = oldRange;
                comp.lastWarRequestTick = oldLastRequest;
                comp.chronicle.Restore(chronicle);
                foreach (Letter letter in Find.LetterStack.LettersListForReading.OfType<Letter>().ToList())
                    if (!letters.Contains(letter)) Find.LetterStack.RemoveLetter(letter);
                if (Find.Archive != null && archive != null)
                    foreach (IArchivable archivable in Find.Archive.ArchivablesListForReading.Where(a => !archive.Contains(a)).ToList())
                        Find.Archive.Remove(archivable);
                foreach (RelationSave saved in savedRelations)
                {
                    Faction faction = comp.FactionById(saved.faction), other = comp.FactionById(saved.other);
                    FactionRelation relation = faction?.RelationWith(other, allowNull: true);
                    if (relation == null) continue;
                    relation.baseGoodwill = saved.goodwill;
                    relation.kind = saved.kind;
                }
            }
        }

        private static void TestBounty(LivingWorldComponent comp, Faction a, Faction b)
        {
            Map home = Neighbourhood.Home;
            if (home == null) { problems.Add("balance: no home map for the born-enemy bounty payment"); return; }
            Bounty bounty = comp.bounties.FirstOrDefault(x => x.id == stagedBounty);
            Figure figure = comp.figures.FirstOrDefault(x => x.id == stagedFigure);
            Pawn pawn = figure?.pawn ?? Find.WorldPawns.AllPawnsAliveOrDead.FirstOrDefault(p => p.thingIDNumber == stagedPawn);
            if (bounty == null || figure == null || pawn == null || pawn.Dead || pawn.Discarded || b.leader == pawn)
            {
                problems.Add("balance: the staged open bounty, figure or pawn did not survive reload");
                return;
            }
            Figures.ResetCache();
            bool oldSetting = LivingWorldMod.Stored.bounties, oldNoHome = Bounties.TestNoHome;
            List<Thing> oldPayment = Bounties.LastPayment;
            var beforeThings = home.listerThings.AllThings.ToList();
            var deeds = comp.deeds.ToList();
            var legends = comp.legends.ToList();
            ChronicleLog.State chronicle = comp.chronicle.Snapshot();
            try
            {
                LivingWorldMod.Stored.bounties = true;
                Bounties.TestNoHome = false;
                Expect(bounty.phase == BountyPhase.Open, "balance: the staged bounty was not open in the old save");
                BountyEnd? why = Bounties.Validate(bounty);
                Expect(why == null, $"balance: the loaded born-enemy bounty was invalid ({why})");
                bounty.phase = BountyPhase.Due;
                bool paid = Bounties.TryPay(bounty);
                Expect(paid && !comp.bounties.Contains(bounty), "balance: the open old-save bounty did not pay");
                Expect(Bounties.LastPayment?.Count == 1 && Bounties.LastPayment[0].stackCount == bounty.reward,
                    "balance: the bounty payment did not drop the reward");
            }
            catch (Exception e) { problems.Add("balance: bounty payment threw " + e.GetBaseException().Message); }
            finally
            {
                foreach (Thing thing in home.listerThings.AllThings.ToList())
                    if (!beforeThings.Contains(thing) && !thing.Destroyed) thing.Destroy();
                LivingWorldMod.Stored.bounties = oldSetting;
                Bounties.TestNoHome = oldNoHome;
                Bounties.LastPayment = oldPayment;
                comp.chronicle.Restore(chronicle);
                comp.deeds.Clear(); comp.deeds.AddRange(deeds);
                comp.legends.Clear(); comp.legends.AddRange(legends);
                CleanupStagedBounty(comp);
            }
        }

        private static void CleanupStagedBounty(LivingWorldComponent comp)
        {
            if (stagedBounty >= 0) comp.bounties.RemoveAll(x => x.id == stagedBounty);
            Figure figure = stagedFigure >= 0 ? comp.figures.FirstOrDefault(x => x.id == stagedFigure) : null;
            if (stagedFigure >= 0) comp.figures.RemoveAll(x => x.id == stagedFigure);
            Pawn pawn = figure?.pawn;
            if (pawn == null && stagedPawn >= 0)
                pawn = Find.WorldPawns.AllPawnsAliveOrDead.FirstOrDefault(p => p.thingIDNumber == stagedPawn);
            if (pawn != null && !pawn.Destroyed && !pawn.Discarded)
            {
                if (Find.WorldPawns.Contains(pawn)) Find.WorldPawns.RemoveAndDiscardPawnViaGC(pawn);
                else pawn.Destroy();
            }
            Figures.ResetCache();
        }

        private static float DrawAround(Action read)
        {
            Rand.PushState(BalanceSeed);
            float before = Rand.Value;
            Rand.PopState();
            Rand.PushState(BalanceSeed);
            float after = 0f;
            try { read(); after = Rand.Value; }
            finally { Rand.PopState(); }
            Expect(before.Equals(after), "balance: raid target choice consumed random draws");
            return after;
        }

        /// <summary>Exercise the actual target chooser, including its claim and siege exemptions.</summary>
        private static void TestRaidRest(LivingWorldComponent comp)
        {
            CompSettlementLife target = comp.activeSettlements.FirstOrDefault(s => s.Settlement.ID == restTown);
            if (target == null || target.Settlement.Faction == null)
            {
                problems.Add("balance: the raid-rest town did not survive reload");
                return;
            }
            if (target.lastFightTicks != restTick) problems.Add("balance: the fight tick did not survive saving");
            FactionState attacker = null;
            CompSettlementLife from = null;
            foreach (FactionState candidate in comp.factionStates.OrderBy(fs => fs.factionId))
            {
                if (candidate.faction == null || candidate.faction.IsPlayer || candidate.faction.defeated
                    || !FactionState.IsSimulated(candidate.faction) || Tributaries.IsClient(candidate.faction)
                    || candidate.faction.def.permanentEnemy || candidate.faction == target.Settlement.Faction) continue;
                foreach (CompSettlementLife source in candidate.settlements)
                {
                    if (!source.Active || source.Settlement.Faction != candidate.faction || source.Settlement == target.Settlement) continue;
                    float distance = Find.WorldGrid.ApproxDistanceInTiles(source.Settlement.Tile, target.Settlement.Tile);
                    if (distance > Military.MaxRaidRange || !Find.WorldReachability.CanReach(source.Settlement.Tile, target.Settlement.Tile)) continue;
                    if (MilitaryAid.UnderSiege(target.Settlement) || Tributaries.HeldFor(target.Settlement) != null) continue;
                    attacker = candidate;
                    from = source;
                    break;
                }
                if (attacker != null) break;
            }
            if (attacker == null || from == null)
            {
                problems.Add("balance: no reachable attacker/town pair for the raid-rest check");
                return;
            }
            Faction owner = target.Settlement.Faction;
            if (!attacker.faction.HostileTo(owner) && !SetPair(attacker.faction, owner, -100, FactionRelationKind.Hostile))
            {
                problems.Add("balance: could not make the raid-rest pair hostile");
                return;
            }
            float oldProsperity = target.prosperity, oldGarrison = target.garrison;
            float[] oldStock = target.stock.ToArray();
            int oldOriginal = target.originalFactionId, oldSiege = MilitaryAid.TestBesiegedId;
            int oldRate = Tuning.T.raidRestDays;
            bool oldReclaim = LivingWorldMod.Stored.reclaimWars;
            try
            {
                // Make this town the unambiguous best target; the filter under test, not target weight, decides the result.
                target.prosperity = 10000f;
                target.garrison = 0f;
                int food = LWDefOf.LW_Food.index;
                if (target.stock.Length <= food) Array.Resize(ref target.stock, food + 1);
                target.stock[food] = 1000000f;
                LivingWorldMod.Stored.reclaimWars = false;
                MilitaryAid.TestBesiegedId = -1;
                Tuning.T.raidRestDays = 0;
                target.lastFightTicks = restTick;
                CompSettlementLife zero = null, oldChoice = null;
                DrawAround(() =>
                {
                    zero = Military.PickTarget(comp, attacker, from);
                    target.lastFightTicks = FactionState.Never;
                    oldChoice = Military.PickTarget(comp, attacker, from);
                });
                Expect(zero == oldChoice, "balance: raidRestDays=0 did not preserve the old target choice");

                Tuning.T.raidRestDays = oldRate;
                target.lastFightTicks = restTick;
                CompSettlementLife recent = Military.PickTarget(comp, attacker, from);
                Expect(recent != target, "balance: a town fought yesterday was chosen");
                target.lastFightTicks = SimClock.Now - 60 * GenDate.TicksPerDay;
                CompSettlementLife mature = Military.PickTarget(comp, attacker, from);
                Expect(mature == target, "balance: a town fought 60 days ago was not selectable");

                target.lastFightTicks = restTick;
                LivingWorldMod.Stored.reclaimWars = true;
                target.originalFactionId = attacker.faction.loadID;
                int claimant = Claims.ClaimantOf(target);
                Expect(claimant == attacker.faction.loadID, $"balance: claimed-town fixture claimant was {claimant}, expected {attacker.faction.loadID}");
                if (claimant == attacker.faction.loadID)
                    Expect(Military.PickTarget(comp, attacker, from) == target, "balance: a claimed town was not selectable");
                target.originalFactionId = oldOriginal;
                LivingWorldMod.Stored.reclaimWars = false;

                MilitaryAid.TestBesiegedId = target.Settlement.ID;
                Expect(MilitaryAid.UnderSiege(target.Settlement), "balance: besieged fixture was not recognized");
                Expect(Military.PickTarget(comp, attacker, from) == target, "balance: a besieged town was not selectable");
            }
            catch (Exception e) { problems.Add("balance: raid-rest check threw " + e.GetBaseException().Message); }
            finally
            {
                Tuning.T.raidRestDays = oldRate;
                LivingWorldMod.Stored.reclaimWars = oldReclaim;
                MilitaryAid.TestBesiegedId = oldSiege;
                target.originalFactionId = oldOriginal;
                target.lastFightTicks = restOriginalTick;
                target.prosperity = oldProsperity;
                target.garrison = oldGarrison;
                target.stock = oldStock;
            }
        }

        private static void TestCourt(LivingWorldComponent comp)
        {
            FactionState court = comp.ExistingStateFor(comp.FactionById(courtFaction));
            if (court == null) { problems.Add("balance: the staged court treasury did not survive reload"); return; }
            Expect(Mathf.Abs(court.treasury - 285000f) < 0.01f, $"balance: old-save treasury was {court.treasury:F1}, not 285000");
            float rate = Tuning.T.courtSpendRate, free = Tuning.T.courtSpendFree;
            var towns = court.settlements.ToList();
            var grievances = court.grievances.ToList();
            float[] amounts = grievances.Select(g => g.amount).ToArray();
            try
            {
                // No income or upkeep: the assertion isolates the court rule itself.
                court.settlements.Clear();
                court.grievances.Clear();
                court.treasury = 285000f;
                FactionEconomy.DailyStep(court, 1f);
                float expected = Mathf.Max(0f, 285000f - (285000f - free) * rate);
                Expect(court.treasury < 285000f && court.treasury >= free - 0.01f,
                    $"balance: the old-save treasury jumped instead of falling toward its level ({court.treasury:F1})");
                Expect(Mathf.Abs(court.treasury - expected) < 0.1f,
                    $"balance: court spending was {court.treasury:F2}, expected {expected:F2}");

                court.treasury = 10000f;
                FactionEconomy.DailyStep(court, 1f);
                Expect(court.treasury < 10000f && court.treasury >= free - 0.01f,
                    "balance: a treasury above the court level did not fall");
                court.treasury = free;
                FactionEconomy.DailyStep(court, 1f);
                Expect(Mathf.Abs(court.treasury - free) < 0.01f, "balance: treasury at the court level changed");
                court.treasury = free - 100f;
                FactionEconomy.DailyStep(court, 1f);
                Expect(Mathf.Abs(court.treasury - (free - 100f)) < 0.01f, "balance: treasury below the court level changed");

                Tuning.T.courtSpendRate = 0f;
                court.treasury = 10000f;
                FactionEconomy.DailyStep(court, 1f);
                Expect(Mathf.Abs(court.treasury - 10000f) < 0.01f, "balance: court rate zero changed the treasury");
                Tuning.T.courtSpendRate = rate;

                // A player has no NPC court ledger; this direct state proves the rule never touches the colony.
                var colony = new FactionState { faction = Faction.OfPlayer, factionId = Faction.OfPlayer.loadID, treasury = 10000f };
                FactionEconomy.DailyStep(colony, 1f);
                Expect(Mathf.Abs(colony.treasury - 10000f) < 0.01f, "balance: the colony treasury was touched");
            }
            catch (Exception e) { problems.Add("balance: court checks threw " + e.GetBaseException().Message); }
            finally
            {
                Tuning.T.courtSpendRate = rate;
                court.settlements.Clear(); court.settlements.AddRange(towns);
                court.grievances.Clear(); court.grievances.AddRange(grievances);
                for (int i = 0; i < amounts.Length; i++) court.grievances[i].amount = amounts[i];
                court.treasury = courtOriginalTreasury;
            }
        }

        private static void CleanupArms(LivingWorldComponent comp)
        {
            if (comp?.lw_armsDeals != null)
                comp.lw_armsDeals.RemoveAll(d => d != null && stagedArmsLedgerIds.Contains(d.chronicleId));
            if (stagedArmsListWasNull && comp?.lw_armsDeals?.Count == 0) comp.lw_armsDeals = null;
            if (comp?.chronicle != null && stagedArmsEntries.Count > 0) comp.chronicle.RemoveEntries(stagedArmsEntries);
            stagedArmsEntries.Clear();
            stagedArmsLedgerIds.Clear();
            stagedArmsReady = false;
            stagedArmsListWasNull = false;
            stagedArmsExpected = stagedArmsValue = 0f;
            stagedArmsOrigin = stagedArmsBuyer = stagedArmsEnemy = -1;
        }

        private static void Cleanup(LivingWorldComponent comp)
        {
            try
            {
                CleanupArms(comp);
                if (initialWarIds != null) comp.wars.RemoveAll(w => w.id == bornWar || !initialWarIds.Contains(w.id));
                else if (bornWar >= 0) comp.wars.RemoveAll(w => w.id == bornWar);
                initialWarIds = null;
                CleanupStagedBounty(comp);
                RestoreRelations(comp);
                RestoreBornState(comp);
            }
            catch (Exception e) { problems.Add("balance: cleanup threw " + e.GetBaseException().Message); }
        }

        private static IEnumerable<string> Final()
        {
            foreach (string problem in problems) yield return problem;
            Log.Message($"[LivingWorld:test] balance: {problems.Count} problem(s); counters remain opt-in");
        }
    }
}
