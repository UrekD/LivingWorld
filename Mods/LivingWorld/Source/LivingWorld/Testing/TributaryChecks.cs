using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace LivingWorld.Testing
{
    /// <summary>
    /// Plans "agency" and "agencycore" (3 days, a fresh game with a fixed seed; "agencycore" runs with Core only): holding conquered towns
    /// (PLAN §4, step A3). The cases are destructive and run on distinct towns of the generated world, one batch of them every in-game
    /// hour after the world's history is done. Nothing is restored for factions, ideologies or the world's history: the game is disposable
    /// (only in-memory switches and counters are put back). Cases that decide how the hold is offered go through the real path (an
    /// assault map made with <c>GetOrGenerateMap</c>, vanilla's own <c>AffectRelationsOnAttacked</c>, the real defeat check and the real map
    /// removal); cases about the stages of the transfer yield the town without a map (<c>Yield(town, null)</c>) and set the snapshot by hand.
    /// A record is saved and reloaded in each state, and the colony's removal-safe state is checked in memory. Tribute and loyalty (step A4) follow in
    /// <c>TributeChecks.cs</c> (the same class), on one held town the cases share and a few that end in a revolt or a loss.
    /// Every plan also gets the daily line and the check that nothing leaks when no town was ever held.
    /// </summary>
    public static partial class TributaryChecks
    {
        private const string Tag = "[LivingWorld:test] agency: ";

        private static readonly List<string> problems = new List<string>();
        private static readonly Queue<(string name, Action run)> queue = new Queue<(string, Action)>();
        private static readonly List<(string name, Action check)> later = new List<(string, Action)>();
        private static readonly HashSet<int> usedTowns = new HashSet<int>();
        private static bool queued, saved;
        private static int ran, skipped;
        private static bool skippedNow, roundTripChecked;
        private static readonly HashSet<string> completed = new HashSet<string>();
        // Ids carried over the halfway save (the objects are new after the reload).
        private static int waitingTownId = -1, heldClientId = -1, releasedClientId = -1, refusedRecordId = -1;
        private static string signature;
        private static int keptClientId = -1, keptTownId = -1;

        /// <summary>The checks of every plan, and the scenario of the agency plans.</summary>
        public static void RegisterTributaries()
        {
            AutoTest.DailyMetrics.Add(TributaryMetrics);
            AutoTest.Checks.Add(NothingLeaks);
            if (AutoTest.Plan == "agencyremoval") AutoTest.Checks.Add(RemovalSaves);
            if (AutoTest.Plan != "agency" && AutoTest.Plan != "agencycore") return;
            AutoTest.Hourly.Add(Step);
            // First, whatever else is registered: it sets the held town up for the payment due after the load (the accrued days, the treasury and the stores),
            // and WorldChecks' snapshot of the round trip must be taken after that, not before.
            AutoTest.BeforeSave.Insert(0, BeforeSave);
            AutoTest.AfterReload.Add(AfterReload);
            AutoTest.Checks.Add(Final);
        }

        private static LivingWorldComponent Comp => LivingWorldComponent.Instance;

        private static bool Agency => AutoTest.Plan.StartsWith("agency", StringComparison.Ordinal);

        private static string TributaryMetrics()
        {
            LivingWorldComponent c = Comp;
            if (c == null || (c.tributaries.Count == 0 && c.clientFactionIds.Count == 0)) return null;
            int yielded = c.tributaries.Count(r => r.state == TributaryState.Yielded), held = c.tributaries.Count(r => r.state == TributaryState.Held);
            int convoys = WorldParty.All.Count(p => p.kind == LWPartyDefOf.LW_Tribute);
            return $"tributaries live={yielded + held} yielded={yielded} held={held} ended={c.tributaries.Count - yielded - held} clients={c.clientFactionIds.Count} created={c.clientFactionsCreated} payments={c.tributaries.Sum(r => r.payments)} missed={c.tributaries.Sum(r => r.missed)} paid={c.tributaries.Sum(r => r.paidTotal):F0} convoys={convoys}";
        }

        /// <summary>Without the colony ever holding a town, nothing of this step exists in the world (the rules about clients are no-ops).</summary>
        private static IEnumerable<string> NothingLeaks()
        {
            LivingWorldComponent c = Comp;
            if (c == null || Agency) yield break;
            if (c.tributaries.Count > 0 || c.clientFactionIds.Count > 0 || c.clientFactionsCreated > 0) yield return $"tributaries without a hold: {c.tributaries.Count} records, {c.clientFactionIds.Count} clients";
            if (Tributaries.StatEnemyBonus != 0) yield return "the deed of holding a town ran without a hold";
            if (Find.LetterStack.LettersListForReading.Any(l => l is ChoiceLetter_TributaryWar || l is ChoiceLetter_TributaryThreat) || Find.Archive.ArchivablesListForReading.Any(a => a is ChoiceLetter_TributaryWar || a is ChoiceLetter_TributaryThreat))
                yield return "a letter of a free town's war without a hold";
        }

        // ---- The driver ------------------------------------------------------------------------------------

        /// <summary>Hourly: the cases, a batch per hour (a long frame is a frame the watchdog sees; the game ticks between batches).</summary>
        private static void Step()
        {
            LivingWorldComponent comp = Comp;
            if (comp == null || !comp.historyDone || saved) return;
            if (later.Count > 0)
            {
                foreach ((string name, Action check) in later.ToArray()) Run("later: " + name, check);
                later.Clear();
            }
            if (!queued)
            {
                queued = true;
                Enqueue();
                comp.RebuildIndexes(seedMissing: true);
            }
            var sw = Stopwatch.StartNew();
            while (queue.Count > 0 && sw.ElapsedMilliseconds < 20000)
            {
                (string name, Action run) = queue.Dequeue();
                Run(name, run);
            }
        }

        private static void Run(string name, Action run)
        {
            int before = problems.Count;
            var sw = Stopwatch.StartNew();
            skippedNow = false;
            try
            {
                run();
            }
            catch (Exception e)
            {
                problems.Add($"{name}: {e.GetType().Name}: {e.Message}\n{e.StackTrace}");
            }
            finally
            {
                foreach (Assault a in open.ToArray())
                {
                    try
                    {
                        Leave(a);
                    }
                    catch (Exception e)
                    {
                        Log.Message($"{Tag}an assault map could not be removed after '{name}': {e.Message}");
                    }
                }
                Tributaries.TestChoice = null;
                Tributaries.TestFailAt = null;
                Tributaries.TestFailCount = 1;
                Tributaries.TestFailAfterCreate = false;
                Tributaries.TestCapOverride = null;
                Tributaries.TestForcedMemes = null;
                Tributaries.TestRevolt = Tributaries.TestLiberate = null;
                Tributaries.TestNoColony = Tributaries.TestNoParty = Tributaries.TestPlaceFails = false;
                PutBack(); // a relation a case set and left is put back, whatever the case did
            }
            ran++;
            if (!skippedNow) completed.Add(name);
            Log.Message($"{Tag}case '{name}' done in {sw.ElapsedMilliseconds} ms, {problems.Count - before} problems");
        }

        private static void Skip(string name, string why)
        {
            skipped++;
            skippedNow = true;
            Log.Message($"{Tag}case '{name}' skipped: {why}");
        }

        private static void Enqueue()
        {
            // The save in the middle must find these in their states: first.
            Add("quest waits across the save", WaitingAcrossSave);
            Add("quest wait ends", QuestWaitEnds);
            Add("real path: outlanders", () => RealPath("OutlanderCivil"));
            Add("real path: rough tribe", () => RealPath("TribeRough"));
            Add("real path: pirates", () => RealPath("Pirate"));
            Add("real path: savage tribe", () => RealPath("TribeSavage"));
            Add("real path: any faction", () => RealPath(null));
            Add("two maps", TwoMaps);
            Add("raze", Raze);
            Add("setting off", SettingOff);
            Add("offer limits", OfferLimits);
            Add("failure: client stage once", () => FailOnce("client stage", TransferStage.ClientReady));
            Add("failure: after the client was made", FailAfterCreate);
            Add("failure: capture stage once", () => FailOnce("capture stage", TransferStage.Captured));
            Add("failure: deed stage once", () => FailOnce("deed stage", TransferStage.DeedDone));
            Add("failure: war stage once", () => FailOnce("war stage", TransferStage.War));
            Add("failure: commit stage once", () => FailOnce("commit stage", TransferStage.Committed));
            Add("failure: aborts before ownership", FailAbort);
            Add("failure: aborts before the client", FailAbortEarly);
            Add("failure: rolls forward from the deed", () => FailRollForward("deed", TransferStage.DeedDone));
            Add("failure: rolls forward from the war", () => FailRollForward("war", TransferStage.War));
            Add("failure: rolls forward from the commit", () => FailRollForward("commit", TransferStage.Committed));
            Add("no empty client: made, then the town changed hands", () => NoEmptyClient("made", null, TributaryState.Refused));
            Add("no empty client: capture failed, then the town changed hands", () => NoEmptyClient("capture failed", TransferStage.Captured, TributaryState.Refused));
            Add("no empty client: deed failed, then the town changed hands", () => NoEmptyClient("deed failed", TransferStage.DeedDone, TributaryState.Lost));
            Add("prepare for removal with transfers under way", PrepareUnderWay);
            Add("retry waits for a quest", RetryQuest);
            Add("cap below zero", CapBelowZero);
            Add("resubmission", Resubmission);
            Add("last town", LastTown);
            Add("cap and budget", CapAndBudget);
            Add("allowConquest off", ConquestOff);
            Add("client rules", ClientRules);
            Add("tribute from a neutral client", TributeNeutral);
            Add("release", ReleaseCase);
            Add("reconcile with the setting off", ReconcileOff);
            Add("ideology: reject clauses", IdeoRejectCase);
            Add("ideology: normal", IdeologyNormal);
            Add("ideology: queued for removal", IdeologyQueued);
            Add("ideology: new faction claims a reused faith", IdeologyCreateClaims);
            Add("ideology: classic mode", IdeologyClassic);
            Add("ideology: reuse branch", IdeologyReuse);
            Add("migration", Migration);
            // Tribute and loyalty: the shared held town first, the cases that end it after.
            Add("tribute: accrual", Accrual);
            Add("tribute: short", Short);
            Add("tribute: rate", RateCase);
            Add("tribute: goods", Goods);
            Add("tribute: goods g1 asked", GoodsAsked);
            Add("tribute: goods g2 none to spare", GoodsAskedShort);
            Add("tribute: goods g3 the cap", GoodsAskedCap);
            Add("tribute: goods g4 keep", GoodsKept);
            Add("tribute: goods g5 silver unchanged", GoodsSilverSame);
            Add("tribute: goods g6 lock", GoodsLock);
            Add("tribute: goods g7 preview is the payment", GoodsPreview);
            Add("tribute: goods g8 preview reads only", GoodsReadsOnly);
            Add("tribute: goods g9 cargo fixed", GoodsCargoFixed);
            Add("tribute: delivery", Delivery);
            Add("tribute: pods", PodsCase);
            Add("tribute: colony gone", ColonyGone);
            Add("tribute: setting off", SwitchedOff);
            Add("tribute: accounting", Accounting);
            Add("loyalty: terms", Loyalty);
            Add("loyalty: engine against the balance table", EngineAgainstTable);
            Add("revolt: gates", RevoltGates);
            Add("tribute: gift", Gift);
            Add("aid: the levy of a held town", AidLevy);
            Add("tribute: convoys when the town changes", ConvoyPolicy);
            Add("revolt: breaks free", BreakFree);
            Add("revolt: liberation", Liberation);
            Add("revolt: hazard and warning", RevoltHazard);
            // Its wars (A5).
            Add("wars: stand with", WarStandWith);
            Add("wars: stand aside", WarStandAside);
            Add("wars: answers count once", WarAnswersOnce);
            Add("wars: stale client", WarStaleClient);
            Add("wars: quest-locked enemy", WarQuestLocked);
            Add("wars: no longer applies", WarNoLongerApplies);
            Add("wars: messages only", WarMessagesOnly);
            Add("wars: threat letter", WarThreat);
            Add("wars: threat letter lasts through the siege", WarThreatSiege);
            Add("legibility: t-matters", TributeMatters);
            Add("legibility: t-goods", TributeGoodsMatters);
            Add("legibility: t-overdue", OverdueBeforeHeld);
            Add("wars: attacked and taken", WarTaken);
            Add("wars: taken back by the old masters", WarTakenBack);
            Add("wars: taken by a third party", WarTakenByThirdParty);
            Add("wars: hooks are no-ops", WarNoOps);
            Add("tribute: due across the save", BoundaryTown); // last: the shared town stays held for the save
        }

        private static void Add(string name, Action run) => queue.Enqueue((name, run));

        private static void Expect(string c, bool ok, string what)
        {
            if (!ok) problems.Add($"{c}: {what}");
        }

        // ---- Helpers ---------------------------------------------------------------------------------------

        private static int Chronicle(ChronicleEventDef def) => Comp.chronicle.entries.Count(e => e.def == def);

        /// <summary>A town the case may spoil: active, nothing tying it down, and not one an earlier case used.</summary>
        private static Settlement PickTown(Func<Settlement, bool> where = null)
        {
            Map home = Neighbourhood.Home;
            foreach (CompSettlementLife c in Comp.activeSettlements.OrderBy(t => home == null ? 0f : Find.WorldGrid.ApproxDistanceInTiles(home.Tile, t.Settlement.Tile)).ThenBy(t => t.Settlement.ID))
            {
                Settlement s = c.Settlement;
                if (usedTowns.Contains(s.ID) || !c.Active || SettlementOps.Protected(s) || Tributaries.RecordFor(s.ID) != null || Tributaries.WasClient(s.Faction)) continue;
                if (where != null && !where(s)) continue;
                usedTowns.Add(s.ID);
                return s;
            }
            return null;
        }

        /// <summary>The town yielded without a map, its defeat settled by hand (the stages of the transfer are what is under test).</summary>
        private static TributaryRecord Yielded(Settlement s, DefeatSnapshot snapshot = DefeatSnapshot.Defeated)
        {
            TributaryRecord r = Tributaries.Yield(s, null);
            r.snapshot = snapshot;
            r.snapshotTick = SimClock.Now;
            return r;
        }

        private static void Pump(TributaryRecord r, int ticks = 6)
        {
            for (int i = 0; i < ticks && Comp.tributaries.Contains(r) && r.state == TributaryState.Yielded; i++) Tributaries.Tick(Comp, r);
        }

        /// <summary>The factions a won assault pleases the colony with: visible, not the old masters, hostile to them.</summary>
        private static int EnemiesOf(Faction old) => Find.FactionManager.AllFactions.Count(f => !f.Hidden && !f.IsPlayer && f != old && f.HostileTo(old));

        /// <summary>Assault maps still standing: a case that ends early (a failed check, an exception) must not leave an NPC map in the world.</summary>
        private static readonly List<Assault> open = new List<Assault>();

        /// <summary>The assault fixture (<see cref="Attack"/>, <see cref="Leave"/>) is internal: the UI tour and the campaign take towns through the same path.</summary>
        internal sealed class Assault
        {
            public Settlement town;
            public Map map;
            public Pawn colonist;
        }

        /// <summary>
        /// An assault as vanilla starts it: the town's map, the relations it spoils (and so the -80 cap of an attacked faction) and vanilla's
        /// recalculation of goodwill situations; then the defenders are gone and one colonist stands on the map.
        /// </summary>
        internal static Assault Attack(Settlement s)
        {
            // KCSG's stale single layout would overrun a later settlement layout's rect (see TownMapChecks.ResetStaleKcsgLayout): each map starts from a cleared static.
            TownMapChecks.ResetStaleKcsgLayout();
            Map map = GetOrGenerateMapUtility.GetOrGenerateMap(s.Tile, new IntVec3(150, 1, 150), null);
            TaggedString letter = "";
            SettlementUtility.AffectRelationsOnAttacked(s, ref letter);
            Find.GoodwillSituationManager.RecalculateAll(canSendHostilityChangedLetter: false);
            foreach (Pawn p in map.mapPawns.AllPawnsSpawned.Where(p => p.Faction == s.Faction).ToList())
            {
                bool leader = p == s.Faction.leader;
                p.DeSpawn();
                // A faction's leader is kept for good; discarding it would leave a saved leader reference null (vanilla logs an error every load).
                Find.WorldPawns.PassToWorld(p, leader ? PawnDiscardDecideMode.KeepForever : PawnDiscardDecideMode.Discard);
            }
            Pawn colonist = PawnGenerator.GeneratePawn(PawnKindDefOf.Colonist, Faction.OfPlayer);
            GenSpawn.Spawn(colonist, CellFinder.RandomClosewalkCellNear(map.Center, map, 20), map);
            var a = new Assault { town = s, map = map, colonist = colonist };
            open.Add(a);
            return a;
        }

        /// <summary>The colony's people walk out (they are not on the map when it goes: a map's removal makes its hostile faction's prisoners of them), then the map is removed as the game does it.</summary>
        internal static void Leave(Assault a)
        {
            open.Remove(a);
            if (a.colonist.Spawned) a.colonist.DeSpawn();
            if (!Find.WorldPawns.Contains(a.colonist)) Find.WorldPawns.PassToWorld(a.colonist);
            if (Current.Game.Maps.Contains(a.map)) Current.Game.DeinitAndRemoveMap(a.map, false);
        }

        /// <summary>The real defeat check, with the test answering the dialog; its problems (a disabled option) are the case's.</summary>
        private static void Defeat(string c, Settlement s, HoldChoice choice)
        {
            Tributaries.TestProblems.Clear();
            Tributaries.TestChoice = choice;
            try
            {
                SettlementDefeatUtility.CheckDefeated(s);
            }
            finally
            {
                Tributaries.TestChoice = null;
            }
            foreach (string p in Tributaries.TestProblems) problems.Add($"{c}: {p}");
        }

        private static Pawn SpawnThreat(Assault a, Faction f)
        {
            PawnKindDef kind = f.def.basicMemberKind ?? f.RandomPawnKind();
            Pawn p = PawnGenerator.GeneratePawn(kind, f);
            // Vanilla counts a pawn as a threat only if it can reach unfogged ground (a map's generator says so): a cell in the open, never inside a closed room.
            IntVec3 cell;
            if (!CellFinder.TryFindRandomCellNear(a.map.Center, a.map, 25, c => OpenGround(c, a.map), out cell) && !CellFinder.TryFindRandomCell(a.map, c => OpenGround(c, a.map), out cell))
                cell = CellFinder.RandomClosewalkCellNear(a.map.Center, a.map, 25);
            GenSpawn.Spawn(p, cell, a.map);
            return p;
        }

        private static bool OpenGround(IntVec3 c, Map map) => c.Standable(map) && !c.Roofed(map) && !c.Fogged(map);

        /// <summary>Why a spawned threat is (not) one for vanilla's defeat check, for a problem line.</summary>
        private static string ThreatState(Pawn p) =>
            $"hostile to the colony {p.HostileTo(Faction.OfPlayer)} ({p.Faction?.PlayerRelationKind}), spawned {p.Spawned}, fogged {p.Spawned && p.Position.Fogged(p.Map)}, active {p.mindState?.Active}, downed {p.Downed}, humanlike {p.RaceProps.Humanlike}";

        private static Faction ClientOf(TributaryRecord r) => Comp.FactionById(r.clientFactionId);

        private static string ExpectedClientDef(FactionDef old)
        {
            switch (old.defName)
            {
                case "OutlanderCivil":
                case "OutlanderRough":
                    return "OutlanderCivil";
                case "TribeCivil":
                case "TribeRough":
                case "TribeSavage":
                    return "TribeCivil";
                default:
                    return null;
            }
        }

        // ---- Cases: the real path -------------------------------------------------------------------------

        /// <summary>
        /// The whole path as a player takes it: attack, defenders gone, the hold dialog's own node (the option must not be disabled), yield (no ruin, no
        /// deed yet, a second defeat check does nothing), the real map removal (the snapshot), then the transfer and everything it must leave behind.
        /// </summary>
        private static void RealPath(string defName)
        {
            string c = "real path " + (defName ?? "any");
            Settlement s = PickTown(t => (defName == null || t.Faction.def.defName == defName) && (defName != null || !t.Faction.def.permanentEnemy));
            if (s == null)
            {
                Skip(c, "no town of that kind");
                return;
            }
            Faction old = s.Faction;
            FactionDef oldDef = old.def;
            int destroyed = Chronicle(LWChronicleDefOf.LW_PlayerDestroyedSettlement), took = Chronicle(LWChronicleDefOf.LW_PlayerTookTown), created = Comp.clientFactionsCreated;
            int factions = Find.FactionManager.AllFactionsListForReading.Count;
            Assault a = Attack(s);
            int cap = Find.GoodwillSituationManager.GetMaxGoodwill(old);
            Log.Message($"{Tag}{c}: {s.Label} of {old.Name} ({oldDef.defName}), goodwill cap while attacked {cap}");
            Expect(c, cap <= -80 || old.HostileTo(Faction.OfPlayer), "the assault did not make the town's faction a hostile one");
            var goodwill = Find.FactionManager.AllFactionsListForReading.Where(FactionState.IsSimulated).ToDictionary(f => f, f => f.PlayerGoodwill);
            Defeat(c, s, HoldChoice.Hold);
            TributaryRecord r = Tributaries.RecordFor(s.ID);
            Expect(c, r != null && r.state == TributaryState.Yielded && r.snapshot == DefeatSnapshot.Pending && r.stage == TransferStage.None, "no yielded record with a pending snapshot after holding");
            if (r == null) return;
            Expect(c, !s.Destroyed && Find.WorldObjects.DestroyedSettlementAt(s.Tile) == null, "yielding destroyed the town or made a ruin");
            Expect(c, Chronicle(LWChronicleDefOf.LW_PlayerDestroyedSettlement) == destroyed && Chronicle(LWChronicleDefOf.LW_PlayerTookTown) == took, "yielding chronicled something");
            Expect(c, goodwill.All(kv => kv.Key.PlayerGoodwill == kv.Value), "yielding changed goodwill (the +20 comes with the transfer)");
            int records = Comp.tributaries.Count;
            var counter = AccessTools.Field(typeof(LivingWorldComponent), "nextId");
            int saved = Comp.IdHighWater;
            try
            {
                counter.SetValue(Comp, int.MaxValue);
                SettlementDefeatUtility.CheckDefeated(s);
            }
            finally { counter.SetValue(Comp, saved); }
            Expect(c, Comp.tributaries.Count == records && !s.Destroyed && !Find.WorldObjects.AnyDestroyedSettlementAt(s.Tile), "a second defeat check did something");
            Leave(a);
            Expect(c, r.snapshot == DefeatSnapshot.Defeated, $"the snapshot at the map's removal is {r.snapshot}");
            int enemies = EnemiesOf(old), bonus = Tributaries.StatEnemyBonus;
            bool onlyTown = SettlementOps.SettlementCount(old) == 1;
            Pump(r);
            Expect(c, r.state == TributaryState.Held && r.stage == TransferStage.Committed, $"the town is {r.state} at stage {r.stage} after the transfer");
            Faction client = ClientOf(r);
            if (client == null)
            {
                problems.Add($"{c}: no client faction");
                return;
            }
            string expected = ExpectedClientDef(oldDef);
            if (expected != null) Expect(c, client.def.defName == expected, $"the client's kind is {client.def.defName} for {oldDef.defName}, expected {expected}");
            else if (oldDef.defName == "Pirate") Expect(c, client.def.defName.StartsWith("Outlander", StringComparison.Ordinal), $"the client's kind is {client.def.defName} for pirates, expected an outlander one");
            Expect(c, client.def == Tributaries.ClientDefFor(oldDef), "the client's kind is not ClientDefFor of the old one");
            Expect(c, client.Name == "LW_Client_Name".Translate(r.townName).Resolve(), $"the client is called '{client.Name}'");
            Find.GoodwillSituationManager.RecalculateAll(canSendHostilityChangedLetter: false);
            int clientCap = Find.GoodwillSituationManager.GetMaxGoodwill(client);
            Expect(c, client.PlayerRelationKind == (clientCap >= 75 ? FactionRelationKind.Ally : FactionRelationKind.Neutral), $"the client is {client.PlayerRelationKind} to the colony with a cap of {clientCap}");
            War war = Diplomacy.ActiveWar(Comp, client, old);
            if (onlyTown) Expect(c, old.defeated && war == null && r.reconquestWarId < 0, "the old masters' last town fell and a reconquest war was started anyway");
            else Expect(c, war != null && r.reconquestWarId == war.id, "no active reconquest war with the old masters");
            CompSettlementLife life = s.GetComponent<CompSettlementLife>();
            Expect(c, s.Faction == client && life != null && life.originalFactionId == client.loadID && !life.Occupied && life.occupiedSinceTicks < 0, "the town is not the client's own");
            Expect(c, Chronicle(LWChronicleDefOf.LW_PlayerTookTown) == took + 1, "the colony taking the town was not chronicled exactly once");
            Expect(c, Tributaries.StatEnemyBonus - bonus == enemies, $"{Tributaries.StatEnemyBonus - bonus} goodwill requests with the old masters' enemies, expected {enemies}");
            Expect(c, SettlementOps.CanLoseLastTown(client) && SettlementOps.CanFall(s), "a free town must be able to fall and its faction not be a required one");
            Expect(c, Comp.clientFactionsCreated == created + 1 && Find.FactionManager.AllFactionsListForReading.Count == factions + 1, "exactly one client faction was made");
            Expect(c, Tributaries.IsClient(client) && Tributaries.WasClient(client) && Tributaries.HeldFor(s) == r, "the lookups do not know the held town");
            if (keptClientId < 0 && !onlyTown)
            {
                keptClientId = client.loadID;
                keptTownId = s.ID;
            }
            else Tributaries.Release(r);
            Comp.clientFactionsCreated = created;
        }

        /// <summary>
        /// Two assaulted maps at once: the first is removed with its defenders beaten (held), the second is removed with a hostile pawn standing on
        /// it (driven out, whatever the first one decided), a third has a threat that is gone just before it is removed (held). The third is left to the
        /// world's own ticks: it must be held at the next hour.
        /// </summary>
        private static void TwoMaps()
        {
            const string c = "two maps";
            Settlement sa = PickTown(), sb = PickTown(), sc = PickTown();
            if (sa == null || sb == null || sc == null)
            {
                Skip(c, "fewer than three towns left");
                return;
            }
            Assault aa = Attack(sa), ab = Attack(sb), ac;
            Defeat(c, sa, HoldChoice.Hold);
            Defeat(c, sb, HoldChoice.Hold);
            TributaryRecord ra = Tributaries.RecordFor(sa.ID), rb = Tributaries.RecordFor(sb.ID);
            if (ra == null || rb == null)
            {
                problems.Add($"{c}: a town did not yield");
                return;
            }
            Faction oldB = sb.Faction;
            Leave(aa);
            Expect(c, ra.snapshot == DefeatSnapshot.Defeated && rb.snapshot == DefeatSnapshot.Pending, $"snapshots {ra.snapshot} and {rb.snapshot} after the first removal");
            for (int i = 0; i < 3; i++) Tributaries.Tick(Comp);
            Expect(c, ra.state == TributaryState.Held && rb.state == TributaryState.Yielded && rb.snapshot == DefeatSnapshot.Pending, "the first town did not become held on its own, or the second was touched");
            Pawn threat = SpawnThreat(ab, oldB);
            Expect(c, !SettlementDefeatUtility.IsDefeated(ab.map, oldB), $"a hostile pawn on the map left the town defeated (the case cannot tell): {ThreatState(threat)}");
            Leave(ab);
            Expect(c, rb.snapshot == DefeatSnapshot.NotDefeated, $"the second snapshot is {rb.snapshot} with a threat on the map");
            Tributaries.Tick(Comp);
            Expect(c, !Comp.tributaries.Contains(rb) && sb.Faction == oldB && !sb.Destroyed, "a town with its defenders standing was not left with its old masters");
            if (!threat.Destroyed) Find.WorldPawns.RemoveAndDiscardPawnViaGC(threat);
            Tributaries.Release(ra);
            // The reverse: a threat that is gone before the removal.
            ac = Attack(sc);
            Defeat(c, sc, HoldChoice.Hold);
            TributaryRecord rc = Tributaries.RecordFor(sc.ID);
            if (rc == null)
            {
                problems.Add($"{c}: the third town did not yield");
                return;
            }
            Pawn gone = SpawnThreat(ac, sc.Faction);
            Expect(c, !SettlementDefeatUtility.IsDefeated(ac.map, sc.Faction), $"the third threat did not count: {ThreatState(gone)}");
            gone.Destroy();
            Leave(ac);
            Expect(c, rc.snapshot == DefeatSnapshot.Defeated, $"the third snapshot is {rc.snapshot} after its threat was gone");
            int id = rc.id;
            later.Add(("the third town is held by the world's own ticks", () =>
            {
                TributaryRecord now = Comp.tributaries.FirstOrDefault(x => x.id == id);
                Expect(c, now != null && now.state == TributaryState.Held, $"the third town is {now?.state.ToString() ?? "gone"} an hour later, not held");
            }));
        }

        /// <summary>Raze keeps vanilla exactly: a ruin and the existing chronicle entry, no record.</summary>
        private static void Raze()
        {
            const string c = "raze";
            Settlement s = PickTown();
            if (s == null)
            {
                Skip(c, "no town left");
                return;
            }
            int destroyed = Chronicle(LWChronicleDefOf.LW_PlayerDestroyedSettlement), records = Comp.tributaries.Count;
            Assault a = Attack(s);
            Defeat(c, s, HoldChoice.Raze);
            Expect(c, s.Destroyed && Find.WorldObjects.AnyDestroyedSettlementAt(s.Tile), "razing left the town standing, or made no ruin");
            Expect(c, Chronicle(LWChronicleDefOf.LW_PlayerDestroyedSettlement) == destroyed + 1, "the destroyed town was not chronicled once");
            Expect(c, Comp.tributaries.Count == records, "razing made a record");
            Leave(a);
        }

        /// <summary>The setting off: no offer, vanilla's destruction (and no record).</summary>
        private static void SettingOff()
        {
            const string c = "setting off";
            Settlement s = PickTown();
            if (s == null)
            {
                Skip(c, "no town left");
                return;
            }
            LivingWorldSettings stored = LivingWorldMod.Stored;
            bool was = stored.tributaries;
            int records = Comp.tributaries.Count;
            Assault a = Attack(s);
            try
            {
                stored.tributaries = false;
                Defeat(c, s, HoldChoice.Hold);
                Expect(c, s.Destroyed && Find.WorldObjects.AnyDestroyedSettlementAt(s.Tile) && Comp.tributaries.Count == records, "with the setting off the town was not destroyed as in vanilla");
                Leave(a);
            }
            finally
            {
                stored.tributaries = was;
            }
        }

        /// <summary>Who is offered the hold: a faction at peace with the colony, a town a quest refers to and a switched off setting get no offer.</summary>
        private static void OfferLimits()
        {
            const string c = "offer limits";
            Settlement s = PickTown(t => !t.Faction.def.permanentEnemy && Diplomacy.Diplomatic(t.Faction));
            if (s == null)
            {
                Skip(c, "no town left");
                return;
            }
            Faction f = s.Faction;
            f.TryAffectGoodwillWith(Faction.OfPlayer, 10 - f.PlayerGoodwill, canSendMessage: false, canSendHostilityLetter: false);
            if (f.HostileTo(Faction.OfPlayer))
            {
                Skip(c, "the faction cannot be made friendly");
                return;
            }
            Expect(c, !Tributaries.Offerable(s), "a town of a faction at peace with the colony is offered");
            f.TryAffectGoodwillWith(Faction.OfPlayer, f.GoodwillToMakeHostile(Faction.OfPlayer), canSendMessage: false, canSendHostilityLetter: false);
            if (!f.HostileTo(Faction.OfPlayer))
            {
                Skip(c, "the faction cannot be made hostile");
                return;
            }
            Expect(c, Tributaries.Offerable(s), "a hostile town is not offered (the case's control)");
            s.questTags ??= new List<string>();
            s.questTags.Add("lwtest");
            Expect(c, !Tributaries.Offerable(s), "a town a quest refers to is offered");
            s.questTags.Remove("lwtest");
            LivingWorldSettings stored = LivingWorldMod.Stored;
            bool was = stored.tributaries;
            try
            {
                stored.tributaries = false;
                Expect(c, !Tributaries.Offerable(s), "with the setting off a town is offered");
            }
            finally
            {
                stored.tributaries = was;
            }
        }

        // ---- Cases: quests and the save ---------------------------------------------------------------------

        /// <summary>A yielded town with a snapshot and a quest tag waits, and is saved like that (the halfway save carries it).</summary>
        private static void WaitingAcrossSave()
        {
            const string c = "quest waits";
            Settlement s = PickTown();
            if (s == null)
            {
                Skip(c, "no town");
                return;
            }
            s.questTags ??= new List<string>();
            s.questTags.Add("lwtest");
            TributaryRecord r = Yielded(s);
            for (int i = 0; i < 3; i++) Tributaries.Tick(Comp, r);
            Expect(c, r.state == TributaryState.Yielded && r.stage == TransferStage.None && s.Faction.loadID == r.oldFactionId, "a town a quest refers to was taken anyway");
            waitingTownId = s.ID;
        }

        /// <summary>A quest attached after the yield waits for the transfer; when it outlasts the wait, the town stays with its old masters.</summary>
        private static void QuestWaitEnds()
        {
            const string c = "quest wait ends";
            Settlement s = PickTown();
            if (s == null)
            {
                Skip(c, "no town");
                return;
            }
            Faction old = s.Faction;
            s.questTags ??= new List<string>();
            s.questTags.Add("lwtest");
            TributaryRecord r = Yielded(s);
            Tributaries.Tick(Comp, r);
            Expect(c, Comp.tributaries.Contains(r), "the record was dropped at once");
            r.snapshotTick = SimClock.Now - (Tuning.T.tributaryTransferWaitDays + 1) * GenDate.TicksPerDay;
            Tributaries.Tick(Comp, r);
            Expect(c, !Comp.tributaries.Contains(r) && s.Faction == old, "the wait is over and the town was not left with its old masters");
        }

        // ---- Cases: the transfer's stages -------------------------------------------------------------------

        private sealed class Case
        {
            public string name;
            public Settlement town;
            public Faction old;
            public TributaryRecord record;
            public int factions, created, took, enemies, bonus, wars;
        }

        /// <summary>A case that needs its town (<paramref name="required"/>) reports none as a problem instead of skipping.</summary>
        private static Case Start(string c, Func<Settlement, bool> where = null, bool pump = false, bool required = false, bool quiet = false)
        {
            Settlement s = PickTown(where);
            if (s == null)
            {
                if (quiet) return null;
                if (required) problems.Add($"{c}: precondition missing: no town left for the case");
                else Skip(c, "no town left");
                return null;
            }
            var x = new Case
            {
                name = c,
                town = s,
                old = s.Faction,
                factions = Find.FactionManager.AllFactionsListForReading.Count,
                created = Comp.clientFactionsCreated,
                took = Chronicle(LWChronicleDefOf.LW_PlayerTookTown),
                enemies = EnemiesOf(s.Faction),
                bonus = Tributaries.StatEnemyBonus,
                wars = Comp.wars.Count,
            };
            x.record = Yielded(s);
            if (pump) Pump(x.record);
            return x;
        }

        /// <summary>A transfer that finished: held, committed, the deed run once, one client faction and at most one war.</summary>
        private static void ExpectDone(Case x)
        {
            TributaryRecord r = x.record;
            Expect(x.name, r.state == TributaryState.Held && r.stage == TransferStage.Committed, $"the town is {r.state} at stage {r.stage}");
            Faction client = ClientOf(r);
            Expect(x.name, client != null && x.town.Faction == client, "the town does not belong to its client");
            Expect(x.name, r.deedParts == 15, $"the deed ran in parts {r.deedParts}");
            Expect(x.name, Chronicle(LWChronicleDefOf.LW_PlayerTookTown) == x.took + 1, "the colony taking the town was not chronicled exactly once");
            Expect(x.name, Tributaries.StatEnemyBonus - x.bonus == x.enemies, $"{Tributaries.StatEnemyBonus - x.bonus} goodwill requests with the old masters' enemies, expected {x.enemies}");
            Expect(x.name, Comp.clientFactionsCreated == x.created + 1 && Find.FactionManager.AllFactionsListForReading.Count == x.factions + 1, "not exactly one client faction was made");
            if (client != null)
            {
                int wars = Comp.wars.Count(w => w.Active && w.Between(client.loadID, x.old.loadID));
                Expect(x.name, wars <= 1 && (wars == 1) == (r.reconquestWarId >= 0), $"{wars} wars between the client and the old masters, the record names {r.reconquestWarId}");
            }
        }

        /// <summary>One failure at a stage, then the retry: whatever was done is not done twice.</summary>
        private static void FailOnce(string what, TransferStage stage)
        {
            string c = "failure at " + what;
            Case x = Start(c);
            if (x == null) return;
            Tributaries.TestFailAt = stage;
            Tributaries.TestFailCount = 1;
            Tributaries.Tick(Comp, x.record);
            Expect(c, x.record.failures == 1 && x.record.state == TributaryState.Yielded, $"after the failure the record has {x.record.failures} failures and is {x.record.state}");
            Expect(c, x.record.stage < stage, $"the record claims stage {x.record.stage} though {stage} failed");
            Tributaries.Tick(Comp, x.record);
            ExpectDone(x);
            Tributaries.Release(x.record);
            Comp.clientFactionsCreated = x.created;
        }

        /// <summary>The client was made and saved, then the stage failed: the retry takes it up and makes no second faction.</summary>
        private static void FailAfterCreate()
        {
            const string c = "failure after the client was made";
            Case x = Start(c);
            if (x == null) return;
            Tributaries.TestFailAfterCreate = true;
            Tributaries.Tick(Comp, x.record);
            Expect(c, x.record.failures == 1 && x.record.clientFactionId >= 0, "the client id was not saved before the failure");
            Expect(c, Find.FactionManager.AllFactionsListForReading.Count == x.factions + 1 && Comp.clientFactionsCreated == x.created + 1, "the failed attempt did not leave exactly one faction on the books");
            Tributaries.Tick(Comp, x.record);
            ExpectDone(x);
            Tributaries.Release(x.record);
            Comp.clientFactionsCreated = x.created;
        }

        /// <summary>The capture keeps failing while the old masters own the town: the record is refused, the client (made already) is defeated, nothing was credited.</summary>
        private static void FailAbort()
        {
            const string c = "failure aborts before ownership";
            Case x = Start(c);
            if (x == null) return;
            Tributaries.TestFailAt = TransferStage.Captured;
            Tributaries.TestFailCount = int.MaxValue;
            for (int i = 0; i < Tributaries.MaxFailures; i++) Tributaries.Tick(Comp, x.record);
            TributaryRecord r = x.record;
            Faction client = ClientOf(r);
            Expect(c, r.state == TributaryState.Refused && client != null && client.defeated, $"the record is {r.state} (client defeated: {client?.defeated})");
            Expect(c, x.town.Faction == x.old && r.deedParts == 0 && Chronicle(LWChronicleDefOf.LW_PlayerTookTown) == x.took && Tributaries.StatEnemyBonus == x.bonus, "the colony was credited with a town it did not get");
            Expect(c, Find.FactionManager.AllFactionsListForReading.Count == x.factions + 1 && Tributaries.WasClient(client), "the client made is not on the books exactly once");
            Comp.clientFactionsCreated = x.created;
        }

        /// <summary>The first stage keeps failing: no client was made, the record goes.</summary>
        private static void FailAbortEarly()
        {
            const string c = "failure aborts before the client";
            Case x = Start(c);
            if (x == null) return;
            Tributaries.TestFailAt = TransferStage.ClientReady;
            Tributaries.TestFailCount = int.MaxValue;
            for (int i = 0; i < Tributaries.MaxFailures; i++) Tributaries.Tick(Comp, x.record);
            Expect(c, !Comp.tributaries.Contains(x.record) && x.town.Faction == x.old, "the record was not dropped with the town left to its old masters");
            Expect(c, Find.FactionManager.AllFactionsListForReading.Count == x.factions && Comp.clientFactionsCreated == x.created, "a faction was made though the first stage never ran");
        }

        /// <summary>A stage after the capture keeps failing once the client owns the town: the transaction is completed, the deed once.</summary>
        private static void FailRollForward(string what, TransferStage stage)
        {
            string c = "failure rolls forward from the " + what;
            Case x = Start(c);
            if (x == null) return;
            Tributaries.TestFailAt = stage;
            Tributaries.TestFailCount = int.MaxValue;
            for (int i = 0; i < Tributaries.MaxFailures; i++) Tributaries.Tick(Comp, x.record);
            ExpectDone(x);
            Tributaries.Release(x.record);
            Comp.clientFactionsCreated = x.created;
        }

        private static Faction ThirdOf(Case x) => Find.FactionManager.AllFactionsListForReading.FirstOrDefault(f => FactionState.IsSimulated(f) && f != x.old && !Tributaries.WasClient(f));

        /// <summary>
        /// A client was made (the transfer failed after that, once), then the town went to a third faction before the retry: the record must
        /// end, and the faction made for it must not stay in the world, alive, owning nothing. Refused while the colony never had the town,
        /// lost once it had.
        /// </summary>
        private static void NoEmptyClient(string what, TransferStage? failAt, TributaryState expected)
        {
            string c = "no empty client, " + what;
            Case x = Start(c);
            if (x == null) return;
            Faction third = ThirdOf(x);
            if (third == null)
            {
                Skip(c, "no third faction");
                return;
            }
            if (failAt == null) Tributaries.TestFailAfterCreate = true;
            else
            {
                Tributaries.TestFailAt = failAt;
                Tributaries.TestFailCount = 1;
            }
            Tributaries.Tick(Comp, x.record);
            Tributaries.TestFailAt = null;
            Faction client = ClientOf(x.record);
            Expect(c, x.record.failures == 1 && client != null && x.record.state == TributaryState.Yielded, $"the setup: {x.record.failures} failures, client {client?.Name ?? "none"}, {x.record.state}");
            if (client == null) return;
            x.town.SetFaction(third);
            Tributaries.Tick(Comp, x.record);
            Expect(c, Comp.tributaries.Contains(x.record) && x.record.state == expected, $"the record is {(Comp.tributaries.Contains(x.record) ? x.record.state.ToString() : "gone")}, expected {expected}");
            Expect(c, client.defeated && SettlementOps.SettlementCount(client) == 0, $"the client made for the town is alive (defeated {client.defeated}) and owns nothing");
            Expect(c, Tributaries.WasClient(client) && !Tributaries.IsClient(client) && Tributaries.HeldFor(x.town) == null, "the client is not a former client, or is held");
            Expect(c, Comp.clientFactionsCreated == x.created + 1 && Find.FactionManager.AllFactionsListForReading.Count == x.factions + 1, "not exactly one client faction on the books");
            Expect(c, x.record.endedTicks >= 0, "the ended record has no end");
            Expect(c, x.record.deedParts == 0 && Chronicle(LWChronicleDefOf.LW_PlayerTookTown) == x.took, "the colony was credited with a town that left its client before the deed");
            Comp.clientFactionsCreated = x.created;
        }

        /// <summary>
        /// Preparing the save for removing the mod while transfers are under way: one past the capture is completed (the client owns the town),
        /// one whose client owns nothing is refused with its faction defeated, one with no client is dropped.
        /// </summary>
        private static void PrepareUnderWay()
        {
            const string c = "prepare with transfers under way";
            Case a = Start(c);
            if (a == null) return;
            Tributaries.TestFailAt = TransferStage.DeedDone;
            Tributaries.TestFailCount = 1;
            Tributaries.Tick(Comp, a.record);
            Tributaries.TestFailAt = null;
            Expect(c, a.record.stage == TransferStage.Captured && a.town.Faction == ClientOf(a.record), "the first record is not past the capture (the setup)");
            Tributaries.PrepareYielded(Comp, a.record);
            ExpectDone(a);
            Tributaries.Release(a.record);
            Comp.clientFactionsCreated = a.created;
            Case b = Start(c);
            if (b == null) return;
            Tributaries.TestFailAfterCreate = true;
            Tributaries.Tick(Comp, b.record);
            Faction made = ClientOf(b.record);
            Expect(c, made != null && b.record.stage == TransferStage.None, "the second record has no client (the setup)");
            Tributaries.PrepareYielded(Comp, b.record);
            Expect(c, Comp.tributaries.Contains(b.record) && b.record.state == TributaryState.Refused && made != null && made.defeated && b.town.Faction == b.old, $"the record with a client but no town is {b.record.state}, its client defeated: {made?.defeated}");
            Comp.clientFactionsCreated = b.created;
            Case d = Start(c);
            if (d == null) return;
            Tributaries.PrepareYielded(Comp, d.record);
            Expect(c, !Comp.tributaries.Contains(d.record) && d.town.Faction == d.old && Comp.clientFactionsCreated == d.created && Find.FactionManager.AllFactionsListForReading.Count == d.factions, "the record with no client was not dropped, or a faction was made for it");
        }

        /// <summary>
        /// The capture failed once; a quest then refers to the town: the retry waits (nothing changes hands), and goes on once the quest is over. A
        /// quest that outlasts the wait ends the record as refused, with its client defeated.
        /// </summary>
        private static void RetryQuest()
        {
            const string c = "retry waits for a quest";
            Case x = Start(c);
            if (x == null) return;
            Tributaries.TestFailAt = TransferStage.Captured;
            Tributaries.TestFailCount = 1;
            Tributaries.Tick(Comp, x.record);
            Tributaries.TestFailAt = null;
            Expect(c, x.record.stage == TransferStage.ClientReady && x.record.failures == 1, "the capture did not fail once (the setup)");
            x.town.questTags ??= new List<string>();
            x.town.questTags.Add("lwtest");
            for (int i = 0; i < 3; i++) Tributaries.Tick(Comp, x.record);
            Expect(c, x.record.state == TributaryState.Yielded && x.town.Faction == x.old && x.record.stage == TransferStage.ClientReady, $"a town a quest refers to was taken on the retry ({x.record.state}, owner {x.town.Faction?.Name})");
            x.town.questTags.Remove("lwtest");
            Tributaries.Tick(Comp, x.record);
            ExpectDone(x);
            Tributaries.Release(x.record);
            Comp.clientFactionsCreated = x.created;
            Case y = Start(c);
            if (y == null) return;
            Tributaries.TestFailAt = TransferStage.Captured;
            Tributaries.TestFailCount = 1;
            Tributaries.Tick(Comp, y.record);
            Tributaries.TestFailAt = null;
            y.town.questTags ??= new List<string>();
            y.town.questTags.Add("lwtest");
            y.record.snapshotTick = SimClock.Now - (Tuning.T.tributaryTransferWaitDays + 1) * GenDate.TicksPerDay;
            Tributaries.Tick(Comp, y.record);
            Faction client = ClientOf(y.record);
            Expect(c, y.record.state == TributaryState.Refused && y.town.Faction == y.old && client != null && client.defeated, $"a quest that outlasted the wait left the record {y.record.state} (owner {y.town.Faction?.Name}), its client defeated: {client?.defeated}");
            y.town.questTags.Remove("lwtest");
            Comp.clientFactionsCreated = y.created;
        }

        /// <summary>A goodwill cap below zero (a modded situation, simulated): refused before ownership changes, the client made for it is defeated.</summary>
        private static void CapBelowZero()
        {
            const string c = "cap below zero";
            Case x = Start(c);
            if (x == null) return;
            Tributaries.TestCapOverride = -5;
            Tributaries.Tick(Comp, x.record);
            TributaryRecord r = x.record;
            Faction client = ClientOf(r);
            Expect(c, r.state == TributaryState.Refused && client != null && client.defeated, $"the record is {r.state}");
            Expect(c, x.town.Faction == x.old && Tributaries.StatEnemyBonus == x.bonus && Chronicle(LWChronicleDefOf.LW_PlayerTookTown) == x.took, "a refused town changed hands or was credited");
            refusedRecordId = r.id;
            Comp.clientFactionsCreated = x.created;
        }

        // ---- Cases: the rest ----------------------------------------------------------------------------------

        /// <summary>
        /// A revolted one-town client held again submits again: the same faction, no capture, nothing new on the budget, no grudge or revenge, and the
        /// budget being spent does not stop the offer.
        /// </summary>
        private static void Resubmission()
        {
            const string c = "resubmission";
            Faction client = keptClientId < 0 ? null : Comp.FactionById(keptClientId);
            var s = LivingWorldComponent.WorldObjectById(keptTownId) as Settlement;
            TributaryRecord held = Tributaries.HeldFor(s);
            if (client == null || s == null || held == null)
            {
                Skip(c, "no client was kept by the real path cases");
                return;
            }
            client.TryAffectGoodwillWith(Faction.OfPlayer, client.GoodwillToMakeHostile(Faction.OfPlayer), canSendMessage: false, canSendHostilityLetter: false);
            Tributaries.Reconcile(Comp);
            Expect(c, held.state == TributaryState.Revolted, $"a client hostile to the colony is {held.state}");
            Expect(c, Tributaries.IsResubmission(s) && Tributaries.WasClient(client) && !Tributaries.IsClient(client), "the revolted town is not a candidate to submit again");
            int created = Comp.clientFactionsCreated, factions = Find.FactionManager.AllFactionsListForReading.Count, revenge = Comp.revenge.Count, took = Chronicle(LWChronicleDefOf.LW_PlayerTookTown);
            float grudge = Diplomacy.GrudgeAgainst(Comp.StateFor(client), Faction.OfPlayer);
            Comp.clientFactionsCreated = Tuning.T.tributaryFactionBudget;
            Expect(c, Tributaries.CannotHold(s) == null, "the spent budget stopped a town that submits again");
            TributaryRecord r = Yielded(s);
            Expect(c, r.resubmit, "the record does not know it submits again");
            Pump(r);
            Expect(c, r.state == TributaryState.Held && ClientOf(r) == client && s.Faction == client, $"the town is {r.state}, its client {ClientOf(r)?.Name}");
            Expect(c, Comp.clientFactionsCreated == Tuning.T.tributaryFactionBudget && Find.FactionManager.AllFactionsListForReading.Count == factions, "submitting again used the budget or made a faction");
            Expect(c, Comp.revenge.Count == revenge && Mathf.Approximately(Diplomacy.GrudgeAgainst(Comp.StateFor(client), Faction.OfPlayer), grudge), "submitting again made a grudge or a revenge");
            Expect(c, r.reconquestWarId < 0 && !client.HostileTo(Faction.OfPlayer), "submitting again started a war or left the town hostile");
            Expect(c, Chronicle(LWChronicleDefOf.LW_PlayerTookTown) == took + 1, "the town taken again was not chronicled once");
            Comp.clientFactionsCreated = created;
            heldClientId = client.loadID;
        }

        /// <summary>The old masters' last town: they are defeated, and there is no war with them.</summary>
        private static void LastTown()
        {
            const string c = "last town";
            int defeated = Chronicle(LWChronicleDefOf.LW_FactionDefeated);
            Case x = Start(c, t => SettlementOps.SettlementCount(t.Faction) == 1 && !Tributaries.WasClient(t.Faction), pump: true);
            if (x == null) return;
            ExpectDone(x);
            Expect(c, x.old.defeated && Chronicle(LWChronicleDefOf.LW_FactionDefeated) == defeated + 1, "the old masters were not defeated, or not chronicled once");
            Expect(c, x.record.reconquestWarId < 0 && Diplomacy.ActiveWar(Comp, ClientOf(x.record), x.old) == null, "a war with a defeated faction was started");
            Tributaries.Release(x.record);
            Comp.clientFactionsCreated = x.created;
        }

        /// <summary>The cap of live records, the budget of client factions, and the town that submits again being exempt from the budget.</summary>
        private static void CapAndBudget()
        {
            const string c = "cap and budget";
            Settlement s = PickTown(t => !Tributaries.IsResubmission(t) && Tributaries.ClientDefFor(t.Faction.def) != null);
            if (s == null)
            {
                Skip(c, "no town");
                return;
            }
            var fakes = new List<TributaryRecord>();
            try
            {
                int max = Tuning.T.tributaryMax;
                Expect(c, Tributaries.CannotHold(s) == null, $"a town cannot be held with {Tributaries.LiveCount(Comp)} records live (the case's control): {Tributaries.CannotHold(s)}");
                for (int i = 0; i < max - Tributaries.LiveCount(Comp); i++)
                    fakes.Add(new TributaryRecord { id = Comp.NextId(), settlementId = -100 - i, state = TributaryState.Yielded, resubmit = true });
                Comp.tributaries.AddRange(fakes);
                string cannot = Tributaries.CannotHold(s);
                Expect(c, cannot == "LW_Hold_Cap".Translate(max).Resolve(), $"with {max} records live the reason is '{cannot}'");
                DiaOption hold = Tributaries.BuildHoldNode(s).options[(int)HoldChoice.Hold];
                Expect(c, hold.disabled && hold.disabledReason == cannot, "the hold option of the dialog is not disabled with the cap's reason");
            }
            finally
            {
                foreach (TributaryRecord f in fakes) Comp.tributaries.Remove(f);
            }
            int was = Comp.clientFactionsCreated;
            try
            {
                Comp.clientFactionsCreated = Tuning.T.tributaryFactionBudget;
                string cannot = Tributaries.CannotHold(s);
                Expect(c, cannot == "LW_Hold_Budget".Translate().Resolve(), $"with the budget spent the reason is '{cannot}'");
            }
            finally
            {
                Comp.clientFactionsCreated = was;
            }
        }

        /// <summary>The transfer is the player's choice: with conquest switched off it still happens.</summary>
        private static void ConquestOff()
        {
            const string c = "allowConquest off";
            LivingWorldSettings stored = LivingWorldMod.Stored;
            bool was = stored.allowConquest;
            Case x;
            try
            {
                stored.allowConquest = false;
                x = Start(c, pump: true);
                if (x == null) return;
                Expect(c, x.record.state == TributaryState.Held && x.town.Faction == ClientOf(x.record), "the transfer did not go ahead with conquest switched off");
            }
            finally
            {
                stored.allowConquest = was;
            }
            Tributaries.Release(x.record);
            Comp.clientFactionsCreated = x.created;
        }

        /// <summary>A held town the colony then lets go: released, not hostile, still a former client after the save.</summary>
        private static void ReleaseCase()
        {
            const string c = "release";
            Case x = Start(c, pump: true);
            if (x == null) return;
            Faction client = ClientOf(x.record);
            int released = Chronicle(LWChronicleDefOf.LW_TributaryReleased);
            Tributaries.Release(x.record);
            Expect(c, x.record.state == TributaryState.Released && !Tributaries.IsClient(client) && Tributaries.WasClient(client), "the released town is not a former client");
            Expect(c, !client.HostileTo(Faction.OfPlayer) && SettlementOps.CanLoseLastTown(client), "the released town is hostile or required");
            Expect(c, Chronicle(LWChronicleDefOf.LW_TributaryReleased) == released + 1 && x.town.Faction == client, "the release was not chronicled once or the town changed hands");
            releasedClientId = client.loadID;
            Comp.clientFactionsCreated = x.created;
        }

        /// <summary>Identity follows the world with the setting off (a town handed to a third faction is lost, quietly), and turning it on again leaves nothing stale.</summary>
        private static void ReconcileOff()
        {
            const string c = "reconcile with the setting off";
            Case x = Start(c, pump: true);
            if (x == null) return;
            Faction client = ClientOf(x.record), third = Find.FactionManager.AllFactionsListForReading.FirstOrDefault(f => FactionState.IsSimulated(f) && f != client && f != x.old);
            if (third == null)
            {
                Skip(c, "no third faction");
                return;
            }
            LivingWorldSettings stored = LivingWorldMod.Stored;
            bool was = stored.tributaries;
            int letters = Find.LetterStack.LettersListForReading.Count;
            try
            {
                x.town.SetFaction(third);
                stored.tributaries = false;
                Tributaries.Reconcile(Comp);
                Expect(c, x.record.state == TributaryState.Lost, $"a town another faction owns is {x.record.state} with the setting off");
                Expect(c, Find.LetterStack.LettersListForReading.Count == letters, "a letter was sent with the setting off");
            }
            finally
            {
                stored.tributaries = was;
            }
            Tributaries.Reconcile(Comp);
            Expect(c, x.record.state == TributaryState.Lost && Find.LetterStack.LettersListForReading.Count == letters, "turning the setting on again changed the record or sent a letter");
            Comp.clientFactionsCreated = x.created;
        }

        // ---- Cases: the client rules -------------------------------------------------------------------------

        private static void ClientRules()
        {
            const string c = "client rules";
            // Towns whose faction has others, so that the old masters live on (a rebellion hands a town back to them).
            Func<Settlement, bool> several = t => SettlementOps.SettlementCount(t.Faction) > 1 && !t.Faction.def.permanentEnemy;
            Case x = Start(c, several, pump: true);
            // The case needs three factions that are neither client nor master. A world of few factions (a short history keeps the starting set) has no room for two masters: the second
            // town is then the first one's master's too, so the other master stays among the three.
            int ruling = Find.FactionManager.AllFactionsListForReading.Count(f => FactionState.IsSimulated(f) && Diplomacy.Diplomatic(f) && !Tributaries.WasClient(f) && Comp.StateFor(f)?.settlements.Count > 0);
            Case y = x == null ? null : ruling < 6 ? Start(c, t => several(t) && t.Faction == x.old, pump: true, quiet: true) : null;
            if (x != null && y == null) y = Start(c, several, pump: true);
            if (x == null || y == null) return;
            if (x.record.state != TributaryState.Held || y.record.state != TributaryState.Held)
            {
                problems.Add($"{c}: two held towns could not be made ({x.record.state}, {y.record.state})");
                return;
            }
            Faction cx = ClientOf(x.record), cy = ClientOf(y.record);
            LivingWorldComponent comp = Comp;
            List<Faction> others = Find.FactionManager.AllFactionsListForReading.Where(f => FactionState.IsSimulated(f) && Diplomacy.Diplomatic(f) && f != cx && f != cy && !Tributaries.WasClient(f)
                && f != x.old && f != y.old && !cx.HostileTo(f) && !cy.HostileTo(f) && comp.StateFor(f)?.settlements.Count > 0).ToList();
            if (others.Count < 3)
            {
                foreach (Faction f in Find.FactionManager.AllFactionsListForReading.Where(f => FactionState.IsSimulated(f) && !Tributaries.WasClient(f)))
                    Log.Message($"[LivingWorld:test] agency: client rules, {f.Name}: diplomatic={Diplomacy.Diplomatic(f)} wasClient={Tributaries.WasClient(f)} master={f == x.old || f == y.old} client={f == cx || f == cy} " +
                        $"hostileToClient={cx.HostileTo(f) || cy.HostileTo(f)} towns={comp.StateFor(f)?.settlements.Count}");
                Skip(c, "fewer than three other factions");
                return;
            }
            Faction n = others[0], n2 = others[1], n3 = others[2];
            // Drift: a client stops short of hostility, an ordinary pair does not (the control).
            cx.TryAffectGoodwillWith(n, -70 - cx.GoodwillWith(n), canSendMessage: false, canSendHostilityLetter: false);
            for (int i = 0; i < 30; i++) Diplomacy.ApplyDrift(cx, n, -3f);
            Expect(c, !cx.HostileTo(n) && cx.GoodwillWith(n) >= -74, $"a client drifted to {cx.GoodwillWith(n)} ({cx.RelationKindWith(n)})");
            n2.TryAffectGoodwillWith(n3, -70 - n2.GoodwillWith(n3), canSendMessage: false, canSendHostilityLetter: false);
            for (int i = 0; i < 30; i++) Diplomacy.ApplyDrift(n2, n3, -3f);
            Expect(c, n2.HostileTo(n3), "the control pair did not drift into hostility (the case cannot tell)");
            Diplomacy.MakePeace(comp, n2, n3);
            // War: the client is never the aggressor, the other side still can be; two clients never fight.
            if (comp.wars.Count(w => w.Active && w.Involves(n.loadID)) < 2)
            {
                Diplomacy.ConsiderWar(comp, comp.StateFor(cx), comp.StateFor(n), 1e6f);
                War war = Diplomacy.ActiveWar(comp, cx, n);
                Expect(c, war != null && war.factionA == n.loadID, $"the war between a client and a neighbour is {(war == null ? "missing" : war.factionA == cx.loadID ? "the client's declaration" : "fine")}");
                if (war != null) Diplomacy.MakePeace(comp, n, cx);
                Diplomacy.ConsiderWar(comp, comp.StateFor(n), comp.StateFor(cx), 1e6f);
                war = Diplomacy.ActiveWar(comp, cx, n);
                Expect(c, war != null && war.factionA == n.loadID, "the neighbour could not declare on the client");
                if (war != null) Diplomacy.MakePeace(comp, n, cx);
            }
            Diplomacy.ConsiderWar(comp, comp.StateFor(cx), comp.StateFor(cy), 1e6f);
            Expect(c, Diplomacy.ActiveWar(comp, cx, cy) == null && !cx.HostileTo(cy), "two free towns went to war");
            // The colony's call to arms is the exception: an allied client may declare.
            Faction enemy = cx.PlayerRelationKind == FactionRelationKind.Ally ? PlayerDiplomacy.CallToArmsTargets(cx).FirstOrDefault(e => !cx.HostileTo(e)) : null;
            if (enemy == null) Log.Message(Tag + "client rules: no call to arms for a client (skipped)");
            else
            {
                bool? outcome = PlayerDiplomacy.TestOutcome;
                PlayerDiplomacy.TestOutcome = true;
                try
                {
                    WorldParty call = PlayerDiplomacy.Send(cx, EnvoyMission.PlayerCallToArms, enemy: enemy);
                    if (call == null) Log.Message(Tag + "client rules: no envoy could be sent to the client (skipped)");
                    else
                    {
                        PlayerDiplomacy.Answer(call);
                        Expect(c, cx.HostileTo(enemy), "an allied client did not answer the colony's call to arms");
                        call.Disband();
                    }
                }
                finally
                {
                    PlayerDiplomacy.TestOutcome = outcome;
                }
            }
            // A client's army never takes or razes a town (forty battles at a strength nothing can resist); a non-client army at the same strength does (the control).
            Settlement home = x.town;
            CompSettlementLife target = comp.activeSettlements.FirstOrDefault(t => t.Settlement.Faction != cx && t.Settlement.Faction != cy && t.Settlement.Faction != n && SettlementOps.SettlementCount(t.Settlement.Faction) > 1 && SettlementOps.CanFall(t.Settlement));
            if (target == null) Log.Message(Tag + "client rules: no town for the battles (skipped)");
            else
            {
                Faction owner = target.Settlement.Faction;
                bool fell = false;
                for (int i = 0; i < 40 && !fell; i++)
                {
                    BattleResult br = AuditFChecks.HostileBattle(cx, home, target, 1e6f);
                    fell = br.captured || br.razed || target.Settlement.Faction != owner || target.Settlement.Destroyed;
                }
                Expect(c, !fell, "a free town's army took or razed a town");
                bool control = false;
                for (int i = 0; i < 60 && !control; i++)
                {
                    BattleResult br = AuditFChecks.HostileBattle(n, home, target, 1e6f);
                    control = br.captured || br.razed;
                }
                Expect(c, control, "a non-client army never took or razed the town in sixty battles (the case cannot tell)");
            }
            // Expansion skips clients (everyone else is made poor, so that nobody founds anything meanwhile).
            var treasuries = comp.factionStates.ToDictionary(fs => fs, fs => fs.treasury);
            try
            {
                foreach (FactionState fs in comp.factionStates) fs.treasury = 0f;
                comp.StateFor(cx).treasury = 5000f;
                Expansion.DailyStep(comp, 1000f);
                Expect(c, PartyBudget.CountOf(LWPartyDefOf.LW_Settlers, cx) == 0 && SettlementOps.SettlementCount(cx) == 1, "a free town sent settlers");
            }
            finally
            {
                foreach (KeyValuePair<FactionState, float> kv in treasuries) kv.Key.treasury = kv.Value;
            }
            // Renewal does not count them; a rebellion never starts in a held town; no tribute is demanded from one.
            comp.RebuildIndexes(seedMissing: false);
            Renewal.Census(comp, out int alive, out _, out _);
            int all = comp.factionStates.Count(fs => fs.faction != null && !fs.faction.defeated && fs.settlements.Count > 0);
            int clients = comp.factionStates.Count(fs => fs.faction != null && !fs.faction.defeated && fs.settlements.Count > 0 && Tributaries.WasClient(fs.faction));
            Expect(c, alive == all - clients && clients >= 2, $"renewal counts {alive} peoples of {all} with {clients} made by the colony");
            // A rebellion hands an occupied town back to its founders (here the old masters): not a held one. The control is a released town.
            Tributaries.Release(y.record);
            bool liberated = Rebels(y, comp), kept = !Rebels(x, comp);
            Expect(c, liberated, "a rebellion did not hand back an occupied town that is not held (the case cannot tell)");
            Expect(c, kept && x.town.Faction == cx && Tributaries.HeldFor(x.town) == x.record, "a held town rose or was handed back by the rebellion step");
            CompSettlementLife life = x.town.GetComponent<CompSettlementLife>();
            life.originalFactionId = cx.loadID;
            life.occupiedSinceTicks = -1;
            life.unrest = 0.35f;
            Expect(c, !PlayerDiplomacy.CanDemandTribute(cx), "tribute can be demanded from a free town of the colony");
            heldClientId = heldClientId >= 0 ? heldClientId : cx.loadID;
            Comp.clientFactionsCreated = x.created;
        }

        /// <summary>The town made occupied and restless, with only it in the daily rebellion step (the step stops at the first town it acts on): did it change hands?</summary>
        private static bool Rebels(Case k, LivingWorldComponent comp)
        {
            CompSettlementLife life = k.town.GetComponent<CompSettlementLife>();
            Faction owner = k.town.Faction;
            life.originalFactionId = k.old.loadID;
            life.occupiedSinceTicks = SimClock.Now;
            life.unrest = 0.95f;
            List<CompSettlementLife> all = comp.activeSettlements.ToList();
            comp.activeSettlements.Clear();
            comp.activeSettlements.Add(life);
            try
            {
                Rebellion.DailyStep(comp, 1000f);
            }
            finally
            {
                comp.activeSettlements.Clear();
                comp.activeSettlements.AddRange(all);
            }
            return k.town.Faction != owner;
        }

        /// <summary>Only the colony's allies are exempt from a demand for tribute by the old rule: a neutral free town is exempt by being a client. The released town is the control.</summary>
        private static void TributeNeutral()
        {
            const string c = "tribute from a neutral client";
            Case x = Start(c);
            if (x == null) return;
            Tributaries.TestCapOverride = 50;
            Pump(x.record);
            Tributaries.TestCapOverride = null;
            Faction client = ClientOf(x.record);
            if (x.record.state != TributaryState.Held || client == null)
            {
                problems.Add($"{c}: the town is {x.record.state}");
                return;
            }
            Expect(c, client.PlayerRelationKind == FactionRelationKind.Neutral, $"the client is {client.PlayerRelationKind} with a cap of 50 (the case cannot tell)");
            FactionState fs = Comp.StateFor(client);
            fs.strength = 0f;
            fs.lastPlayerTributeTick = FactionState.Never;
            Expect(c, !PlayerDiplomacy.CanDemandTribute(client), "tribute can be demanded from a neutral free town of the colony");
            Tributaries.Release(x.record);
            Expect(c, PlayerDiplomacy.CanDemandTribute(client), "tribute cannot be demanded from the released town (the case cannot tell)");
            Comp.clientFactionsCreated = x.created;
        }

        // ---- Cases: ideology ------------------------------------------------------------------------------------

        private static bool Faith(string c)
        {
            if (ModsConfig.IdeologyActive) return true;
            Skip(c, "Ideology is not active");
            return false;
        }

        /// <summary>The client takes up the old faith (the leader too); every ideo that was registered still is.</summary>
        private static void IdeologyNormal()
        {
            const string c = "ideology normal";
            if (!Faith(c)) return;
            Case x = Start(c, t => t.Faction.ideos?.PrimaryIdeo != null);
            if (x == null) return;
            Ideo faith = x.old.ideos.PrimaryIdeo;
            var before = new HashSet<Ideo>(Find.IdeoManager.IdeosListForReading);
            Pump(x.record);
            Faction client = ClientOf(x.record);
            Expect(c, x.record.state == TributaryState.Held && client != null, "the transfer did not finish");
            if (client == null) return;
            if (IdeoUtility.CanUseIdeo(client.def, faith, Rebellion.IdeoParms(client.def)))
                Expect(c, client.ideos.PrimaryIdeo == faith && (client.leader?.ideo?.Ideo == faith || client.leader?.DevelopmentalStage.Baby() == true || client.leader?.ideo == null), "the client's faith is not the conquered one");
            Expect(c, before.All(i => Find.IdeoManager.IdeosListForReading.Contains(i)), "an ideo was removed");
            Expect(c, Find.IdeoManager.IdeosListForReading.Contains(client.ideos.PrimaryIdeo), "the client's faith is not registered");
            // Already the client's faith: nothing happens (and nothing is removed).
            int count = Find.IdeoManager.IdeosListForReading.Count;
            Tributaries.AdoptOldIdeo(x.old, client);
            Expect(c, client.ideos.PrimaryIdeo == (IdeoUtility.CanUseIdeo(client.def, faith, Rebellion.IdeoParms(client.def)) ? faith : client.ideos.PrimaryIdeo) && Find.IdeoManager.IdeosListForReading.Count == count, "adopting a faith the client already has changed something");
            // A faith the kind cannot use is refused: the forced meme the ideo lacks.
            MemeDef missing = DefDatabase<MemeDef>.AllDefsListForReading.FirstOrDefault(m => !faith.memes.Contains(m));
            if (missing != null)
            {
                IdeoGenerationParms parms = Rebellion.IdeoParms(client.def);
                parms.forcedMemes = new List<MemeDef> { missing };
                Expect(c, !IdeoUtility.CanUseIdeo(client.def, faith, parms), "an ideo without the kind's forced meme was accepted");
                // AdoptOldIdeo asks with the kind's own parms: with a forced meme the old faith lacks, the faith the client has stays; without it, the old one comes back.
                Ideo other = Find.IdeoManager.IdeosListForReading.FirstOrDefault(i => i != faith);
                if (other != null && IdeoUtility.CanUseIdeo(client.def, faith, Rebellion.IdeoParms(client.def)))
                {
                    client.ideos.SetPrimary(other);
                    Tributaries.TestForcedMemes = new List<MemeDef> { missing };
                    try
                    {
                        Tributaries.AdoptOldIdeo(x.old, client);
                        Expect(c, client.ideos.PrimaryIdeo == other, "the old faith was taken up though it lacks a meme the client's kind forces");
                    }
                    finally
                    {
                        Tributaries.TestForcedMemes = null;
                    }
                    Tributaries.AdoptOldIdeo(x.old, client);
                    Expect(c, client.ideos.PrimaryIdeo == faith, "the old faith was not taken up again without the forced meme (the case cannot tell)");
                }
            }
            Tributaries.Release(x.record);
            Comp.clientFactionsCreated = x.created;
        }

        /// <summary>The agency world: Ideology on and not classic mode (classic gives every faction the colony's ideo, so there is no faith to hand over). Anything the case then lacks is a problem, not a skip.</summary>
        private static bool AgencyFaith(string c)
        {
            if (!Faith(c)) return false;
            if (!Find.IdeoManager.classicMode) return true;
            Skip(c, "classic mode");
            return false;
        }

        /// <summary>
        /// The errors vanilla logged for removing an ideo a faction still holds (<c>IdeoManager.Remove</c>). A count of the log's messages: the log drops the oldest past
        /// a cap, so on a very long run the difference can read 0 for an error that was logged. The cases below also assert the manager's list and the faction's primary,
        /// which do not depend on the log; those are the assertions that decide, this one only names the error.
        /// </summary>
        private static int RemovedIdeoErrors() => Log.Messages.Where(m => m.type == LogMessageType.Error && m.text.Contains("which was removed")).Sum(m => m.repeats);

        /// <summary>The seed the ideology cases make their ideos and factions under (the world's own random stream is left alone).</summary>
        private const int IdeoCaseSeed = 0x1DE0C1A1;

        /// <summary>
        /// Every clause of <see cref="IdeoUtility.CanUseIdeo"/> the ideo fails for the kind (not just the first), and "solid" (first) when the ideo is solid, each with the def at fault
        /// (a meme, a culture, a precept, a style; null for "solid"). An empty list (but for "solid") means the ideo is usable.
        /// </summary>
        internal static List<(string clause, Def def)> IdeoReject(FactionDef def, Ideo ideo, IdeoGenerationParms parms)
        {
            var list = new List<(string clause, Def def)>();
            if (ideo.solid) list.Add(("solid", null));
            if (def.allowedCultures != null && !def.allowedCultures.Contains(ideo.culture)) list.Add(("culture", ideo.culture));
            if (def.requiredMemes != null)
                foreach (MemeDef m in def.requiredMemes)
                    if (!ideo.memes.Contains(m)) list.Add(("requiredMeme", m));
            foreach (MemeDef m in ideo.memes)
                if (!IdeoUtility.IsMemeAllowedFor(m, def)) list.Add(("meme", m));
            if (parms.disallowedPrecepts != null)
                foreach (Precept p in ideo.PreceptsListForReading)
                    if (parms.disallowedPrecepts.Contains(p.def)) list.Add(("disallowedPrecept", p.def));
            if (parms.forcedMemes != null && !ideo.memes.Any(parms.forcedMemes.Contains))
                foreach (MemeDef m in parms.forcedMemes) list.Add(("forcedMeme", m));
            if (parms.disallowedMemes != null)
                foreach (MemeDef m in ideo.memes)
                    if (parms.disallowedMemes.Contains(m)) list.Add(("disallowedMeme", m));
            if (parms.styles != null)
                foreach (StyleCategoryDef style in parms.styles)
                    if (!ideo.thingStyleCategories.Any(inner => inner.category == style)) list.Add(("style", style));
            foreach (Precept_Ritual r in ideo.PreceptsListForReading.OfType<Precept_Ritual>())
                if (!RitualPatternDef.CanUseWithTechLevel(def.techLevel, r.minTechLevel, r.maxTechLevel)) list.Add(("ritualTech", r.def));
            foreach (Precept_Role role in ideo.PreceptsListForReading.OfType<Precept_Role>())
                if (!role.apparelRequirements.NullOrEmpty() && role.apparelRequirements.Any(req => !req.Compatible(ideo, def))) list.Add(("roleApparel", role.def));
            return list;
        }

        /// <summary>The def comes from a mod that is not one of the game's own (a foreign def is not ours to fix).</summary>
        internal static bool ModContent(Def def) => def?.modContentPack != null && !def.modContentPack.IsOfficialMod;

        /// <summary>
        /// Whether a precondition that no usable ideo could be made is another mod's: every attempt failed, and every failing clause names a def of a mod that is not official ("solid",
        /// a clause with an official def, or an attempt with no clause at all keeps the problem). <paramref name="tally"/> counts the clauses, each with its def and mod.
        /// </summary>
        private static bool IdeoRejectForeign(List<List<(string clause, Def def)>> attempts, out string tally)
        {
            var counts = new SortedDictionary<string, int>(StringComparer.Ordinal);
            bool foreign = attempts.Count > 0;
            foreach (List<(string clause, Def def)> attempt in attempts)
            {
                if (attempt.Count == 0) foreign = false;
                foreach ((string clause, Def def) in attempt)
                {
                    string key = $"{clause}: {def?.defName ?? "-"} ({def?.modContentPack?.PackageId ?? "-"})";
                    counts.TryGetValue(key, out int n);
                    counts[key] = n + 1;
                    if (!ModContent(def)) foreign = false;
                }
            }
            tally = attempts.Count == 0 ? "no attempt" : string.Join("; ", counts.Select(kv => $"{kv.Key} x{kv.Value}"));
            return foreign;
        }

        /// <summary>The last <see cref="MadeIdeo"/> that made none: whether another mod's content is the only reason, and the tally of the reasons.</summary>
        private static bool madeForeign;
        private static string madeTally = "";

        /// <summary>An ideo the kind can use (by the parms of <see cref="Rebellion.IdeoParms"/>), made but not registered; null when a few tries gave none (then <see cref="madeTally"/> says why).</summary>
        private static Ideo MadeIdeo(FactionDef def)
        {
            IdeoGenerationParms parms = Rebellion.IdeoParms(def);
            parms.forFaction = def;
            var attempts = new List<List<(string clause, Def def)>>();
            using (FactionNaming.Scope(def))
            {
                for (int i = 0; i < 20; i++)
                {
                    Ideo ideo = IdeoGenerator.GenerateIdeo(parms);
                    IdeoGenerationParms check = Rebellion.IdeoParms(def);
                    if (!ideo.solid && IdeoUtility.CanUseIdeo(def, ideo, check)) return ideo;
                    attempts.Add(IdeoReject(def, ideo, check));
                }
            }
            madeForeign = IdeoRejectForeign(attempts, out madeTally);
            return null;
        }

        /// <summary>
        /// The clauses of an ideo's rejection, on a stub ideo (two memes, no precepts; nothing of the world is read): a Core meme the kind does not allow is a clause with an official
        /// def; a precept of a (stubbed) foreign mod is a foreign def; the two together are a two-entry list that is not foreign, and the foreign one alone is.
        /// </summary>
        private static void IdeoRejectCase()
        {
            const string c = "ideology: reject clauses";
            if (!Faith(c)) return;
            List<MemeDef> memes = DefDatabase<MemeDef>.AllDefsListForReading.Where(m => m.factionWhitelist.NullOrEmpty() && m.modContentPack?.IsOfficialMod == true).Take(2).ToList();
            if (memes.Count < 2)
            {
                Skip(c, "fewer than two plain memes from the game's own mods");
                return;
            }
            var ideo = new Ideo { memes = new List<MemeDef>(memes) };
            var kind = new FactionDef { defName = "LW_TestKindForIdeoReject", techLevel = TechLevel.Industrial };
            IdeoGenerationParms parms = Rebellion.IdeoParms(kind);
            Expect(c, IdeoReject(kind, ideo, parms).Count == 0 && IdeoUtility.CanUseIdeo(kind, ideo, parms), "the test kind does not accept the stub ideo (the case cannot tell)");
            // A Core meme the kind does not allow: that clause, once, with an official def.
            MemeDef barred = memes[0];
            kind.allowedMemes = new List<MemeDef> { memes[1] };
            List<(string clause, Def def)> one = IdeoReject(kind, ideo, parms);
            Expect(c, one.Count == 1 && one[0].clause == "meme" && one[0].def == barred && !ModContent(barred), $"the barred meme gave {string.Join(", ", one.Select(e => e.clause + ":" + e.def?.defName))}, expected one 'meme' clause with the official {barred.defName}");
            Expect(c, !IdeoUtility.CanUseIdeo(kind, ideo, parms), "IdeoUtility.CanUseIdeo accepts an ideo the reject list refuses");
            // A precept of a mod that is not official, which the kind's parms disallow: a second clause, from a foreign def.
            var pack = (ModContentPack)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(typeof(ModContentPack));
            AccessTools.Field(typeof(ModContentPack), "packageIdInt")?.SetValue(pack, "lw.test.foreignmod");
            var foreignDef = new PreceptDef { defName = "LW_TestForeignPrecept", modContentPack = pack };
            Expect(c, ModContent(foreignDef) && !ModContent(barred) && !ModContent(null), "ModContent does not tell a foreign def from an official one");
            parms.disallowedPrecepts = new List<PreceptDef> { foreignDef };
            ideo.PreceptsListForReading.Add(new Precept { def = foreignDef });
            List<(string clause, Def def)> both = IdeoReject(kind, ideo, parms);
            Expect(c, both.Count == 2 && both[0].def == barred && both[1].clause == "disallowedPrecept" && both[1].def == foreignDef, $"a barred meme and a disallowed foreign precept gave {string.Join(", ", both.Select(e => e.clause + ":" + e.def?.defName))}, expected two clauses");
            Expect(c, !IdeoRejectForeign(new List<List<(string clause, Def def)>> { both }, out _), "an attempt that fails an official clause too was taken for another mod's");
            kind.allowedMemes = null;
            List<(string clause, Def def)> foreignOnly = IdeoReject(kind, ideo, parms);
            Expect(c, foreignOnly.Count == 1 && foreignOnly[0].def == foreignDef && IdeoRejectForeign(new List<List<(string clause, Def def)>> { foreignOnly, foreignOnly }, out string tally) && tally.Contains("lw.test.foreignmod"),
                $"a foreign precept alone gave {string.Join(", ", foreignOnly.Select(e => e.clause + ":" + e.def?.defName))}, expected one clause that reads as another mod's");
            Expect(c, !IdeoRejectForeign(new List<List<(string clause, Def def)>> { foreignOnly, new List<(string clause, Def def)>() }, out _) && !IdeoRejectForeign(new List<List<(string clause, Def def)>>(), out _), "an attempt with no clause, or no attempt, was taken for another mod's");
            Expect(c, !IdeoRejectForeign(new List<List<(string clause, Def def)>> { new List<(string clause, Def def)> { ("solid", null) } }, out _), "a solid ideo was taken for another mod's");
        }

        /// <summary>A faction that was made for a case is taken out of the world (vanilla's own removal, which only a temporary faction gets); false when it is still there.</summary>
        private static bool RemoveFaction(Faction f)
        {
            if (f == null) return true;
            System.Reflection.MethodInfo remove = AccessTools.Method(typeof(FactionManager), "Remove", new[] { typeof(Faction) });
            if (remove == null) return false;
            f.temporary = true;
            remove.Invoke(Find.FactionManager, new object[] { f });
            return !Find.FactionManager.AllFactionsListForReading.Contains(f);
        }

        /// <summary>
        /// The manager's private removal queue holds an old faith (as when the old faction's last holder went), and the client that takes it up pulls it off, so the
        /// manager's next tick neither logs an error nor removes it; a faith the manager no longer has is not taken at all. The faith is made here (an ideo the
        /// client's kind can use) and the old faction is made to hold it for the moment of the hand-over, so the case never depends on what the world holds.
        /// Vanilla's tick removes EVERY queued ideo (<c>IdeoManager.IdeoManagerTick</c> does not look at who holds it again) and logs once per faction that still holds one,
        /// and ticks the precepts of EVERY ideo it lists, so for the tick the queue and the manager's list are both held to the case's own faith (as
        /// <see cref="IdeologyCreateClaims"/> holds the list to its own ideos) and put back as they were after; nothing the world holds is ticked or removed. The client's
        /// leader is set aside for the case (<c>AdoptOldIdeo</c> would move the leader's ideo too, and vanilla's <c>SetIdeo</c> draws on the world's random stream, rolls
        /// certainty, can divorce the leader and post a letter; <see cref="IdeologyNormal"/> covers the leader), so only the faction's primary is asserted here.
        /// Without <see cref="Faiths.Claim"/> doing its work (a body that only returns true, the state before the fix): the unregistered faith is claimed and taken
        /// ("an ideo the manager does not have was claimed", "the client took an ideo the manager does not have"); the registered faith stays queued ("still queued for removal"),
        /// the tick removes it from under the client (the "which was removed" error and "the client's faith was removed from the manager"). A body that returns false
        /// fails the first Expect of the queued part ("the client did not take up the old faith").
        /// </summary>
        private static void IdeologyQueued()
        {
            const string c = "ideology queued for removal";
            if (!AgencyFaith(c)) return;
            Case x = Start(c, t => t.Faction.ideos != null, required: true);
            if (x == null) return;
            Pump(x.record);
            Faction client = ClientOf(x.record);
            IdeoManager manager = Find.IdeoManager;
            List<Ideo> queue = Faiths.TestRemovalQueue();
            string missing = x.record.state != TributaryState.Held || client == null ? $"the town did not become a held client ({x.record.state})"
                : client.ideos?.PrimaryIdeo == null ? "the client has no ideo"
                : queue == null ? "the ideo manager's removal queue was not found"
                : null;
            Ideo faith = null;
            if (missing == null)
            {
                madeForeign = false;
                madeTally = "";
                Rand.PushState(IdeoCaseSeed);
                try
                {
                    faith = MadeIdeo(client.def);
                }
                finally
                {
                    Rand.PopState();
                }
                if (faith == null) missing = $"no ideo the client's kind can use could be made ({madeTally})";
            }
            if (missing != null)
            {
                // Another mod's content that no ideo of this world can satisfy (VFE Tribals' rituals cap the tech level, say) is no fault of ours: the case is skipped, naming it.
                if (faith == null && madeForeign) Skip(c, madeTally);
                else problems.Add($"{c}: precondition missing: {missing}");
                if (client != null) Tributaries.Release(x.record);
                Comp.clientFactionsCreated = x.created;
                return;
            }
            Ideo mine = client.ideos.PrimaryIdeo, oldPrimary = x.old.ideos.PrimaryIdeo;
            Pawn leader = client.leader;
            List<Ideo> list = manager.IdeosListForReading; // the manager's own list
            var originalIdeos = new List<Ideo>(list);
            var originalQueue = new List<Ideo>(queue);
            Action reset = () =>
            {
                client.ideos.SetPrimary(mine);
                x.old.ideos.SetPrimary(oldPrimary);
            };
            try
            {
                client.leader = null; // AdoptOldIdeo moves the leader's ideo only when there is a leader (see above)
                // A faith the manager does not have (made, never registered): not claimed, not taken. It is a primary only for these two calls (nothing ticks in them).
                x.old.ideos.SetPrimary(faith);
                bool claimed = Faiths.Claim(faith);
                Tributaries.AdoptOldIdeo(x.old, client);
                Ideo took = client.ideos.PrimaryIdeo;
                reset();
                Expect(c, !claimed, "an ideo the manager does not have was claimed");
                Expect(c, took == mine, "the client took an ideo the manager does not have");
                // Registered and queued for removal (the queue holds this faith and nothing else, so the tick below can only remove what the case made).
                manager.Add(faith);
                queue.Clear();
                queue.Add(faith);
                x.old.ideos.SetPrimary(faith);
                Tributaries.AdoptOldIdeo(x.old, client);
                x.old.ideos.SetPrimary(oldPrimary);
                Expect(c, client.ideos.PrimaryIdeo == faith, "the client did not take up the old faith");
                Expect(c, !queue.Contains(faith), "the old faith is still queued for removal after a faction took it");
                int errors = RemovedIdeoErrors();
                // The manager lists the case's faith alone for its tick (the world's ideos are neither ticked nor removed; the holder scan of a removal is over the factions).
                list.Clear();
                list.Add(faith);
                bool kept = false;
                Rand.PushState(IdeoCaseSeed); // the faith's precepts tick: not on the world's random stream
                try
                {
                    manager.IdeoManagerTick();
                }
                finally
                {
                    Rand.PopState();
                    kept = list.Contains(faith);
                    list.Clear();
                    list.AddRange(originalIdeos);
                    if (kept) list.Add(faith); // out again below
                }
                Expect(c, RemovedIdeoErrors() == errors, "the manager removed an ideo a faction holds (logged an error)");
                Expect(c, kept, "the client's faith was removed from the manager");
                Expect(c, client.ideos.PrimaryIdeo == faith, "the client lost its faith");
            }
            finally
            {
                client.leader = leader;
                reset();
                queue.Clear();
                queue.AddRange(originalQueue);
                // Only the case's own faith is taken out again (nobody holds it any more).
                if (list.Contains(faith)) manager.Remove(faith);
                Expect(c, list.SequenceEqual(originalIdeos), "the manager's ideos are not what they were before the case");
                Faiths.TestInvalidate();
            }
            Tributaries.Release(x.record);
            Comp.clientFactionsCreated = x.created;
        }

        /// <summary>
        /// A new faction (<see cref="Rebellion.CreateFaction"/>) that reuses a registered ideo while the manager has all of them queued for removal: the faith it got is off
        /// the queue and survives the manager's tick. Vanilla's pick (<c>FactionIdeosTracker.ChooseOrGenerateIdeo</c>) reuses one of the manager's non-solid ideos the kind can use
        /// once ten are about (or by chance) and does not look at the queue. To make that pick fall on the case's ideos alone, the manager's list is held to ten ideos the case made
        /// for the duration of the call (the real list is put back after), and the queue to those ten: the tick then removes only what the case made (the nine unused), never
        /// an ideo the colony or another faction holds. Without <see cref="Faiths.Claim"/> taking the faith off the queue (a no-op body): "the faith the new faction reuses is still
        /// queued for removal" fires first, then the tick removes it from the new faction (the "which was removed" error: "the manager removed an ideo the new faction holds")
        /// and "the new faction's faith was removed from the manager". The faction, its leader and the ten ideos are taken out again.
        /// </summary>
        private static void IdeologyCreateClaims()
        {
            const string c = "ideology new faction claims a reused faith";
            if (!AgencyFaith(c)) return;
            IdeoManager manager = Find.IdeoManager;
            List<Ideo> queue = Faiths.TestRemovalQueue();
            FactionDef def = DefDatabase<FactionDef>.GetNamedSilentFail("OutlanderCivil");
            string missing = def == null || !def.humanlikeFaction || def.fixedIdeo ? "no outlander faction kind that makes its own ideo"
                : queue == null ? "the ideo manager's removal queue was not found"
                : null;
            if (missing != null)
            {
                problems.Add($"{c}: precondition missing: {missing}");
                return;
            }
            List<Ideo> list = manager.IdeosListForReading; // the manager's own list
            var originalIdeos = new List<Ideo>(list);
            var originalQueue = new List<Ideo>(queue);
            int factions = Find.FactionManager.AllFactionsListForReading.Count;
            var made = new List<Ideo>();
            Faction f = null;
            Pawn leader = null;
            Rand.PushState(IdeoCaseSeed);
            try
            {
                IdeoGenerationParms parms = Rebellion.IdeoParms(def);
                parms.forFaction = def;
                using (FactionNaming.Scope(def))
                    for (int i = 0; i < 10; i++) made.Add(IdeoGenerator.GenerateIdeo(parms));
                if (!made.Any(i => !i.solid && IdeoUtility.CanUseIdeo(def, i, Rebellion.IdeoParms(def))))
                {
                    bool foreign = IdeoRejectForeign(made.Select(i => IdeoReject(def, i, Rebellion.IdeoParms(def))).ToList(), out string tally);
                    if (foreign) Skip(c, tally);
                    else problems.Add($"{c}: precondition missing: none of ten ideos made for {def.defName} is one it can reuse ({tally})");
                    return;
                }
                list.Clear();
                foreach (Ideo ideo in made) manager.Add(ideo);
                queue.Clear();
                queue.AddRange(made); // whichever one the faction reuses is queued
                f = Rebellion.CreateFaction(def);
                leader = f.leader;
                Ideo got = f.ideos?.PrimaryIdeo;
                Expect(c, got != null && made.Contains(got), "the new faction did not reuse one of the ideos the case made (the case cannot tell)");
                Expect(c, got != null && !queue.Contains(got), "the faith the new faction reuses is still queued for removal");
                int errors = RemovedIdeoErrors();
                manager.IdeoManagerTick();
                Expect(c, RemovedIdeoErrors() == errors, "the manager removed an ideo the new faction holds (logged an error)");
                Expect(c, got != null && list.Contains(got) && f.ideos.PrimaryIdeo == got, "the new faction's faith was removed from the manager");
            }
            finally
            {
                Rand.PopState();
                bool gone = RemoveFaction(f);
                if (!gone) problems.Add($"{c}: the faction the case made could not be removed");
                if (gone && leader != null && Find.WorldPawns.Contains(leader)) Find.WorldPawns.RemoveAndDiscardPawnViaGC(leader);
                foreach (Ideo ideo in made.ToList())
                    if (list.Contains(ideo) && (gone || f?.ideos == null || !f.ideos.AllIdeos.Contains(ideo))) manager.Remove(ideo);
                List<Ideo> kept = list.ToList(); // an ideo a faction that could not be removed still holds
                list.Clear();
                list.AddRange(originalIdeos);
                list.AddRange(kept.Where(i => !list.Contains(i)));
                queue.Clear();
                queue.AddRange(originalQueue);
                Expect(c, Find.FactionManager.AllFactionsListForReading.Count == factions, "the case left a faction in the world");
                Expect(c, list.SequenceEqual(originalIdeos), "the manager's ideos are not what they were before the case");
                Faiths.TestInvalidate();
            }
        }

        /// <summary>Classic mode: the client shares the colony's ideo, which is still registered, and every colonist keeps theirs.</summary>
        private static void IdeologyClassic()
        {
            const string c = "ideology classic mode";
            if (!Faith(c)) return;
            IdeoManager manager = Find.IdeoManager;
            bool was = manager.classicMode;
            Ideo mine = Faction.OfPlayer.ideos?.PrimaryIdeo;
            if (mine == null)
            {
                Skip(c, "the colony has no primary ideo");
                return;
            }
            var colonists = PawnsFinder.AllMaps_FreeColonists.ToDictionary(p => p, p => p.ideo?.Ideo);
            Case x = null;
            try
            {
                manager.classicMode = true;
                x = Start(c);
                if (x == null) return;
                Pump(x.record);
            }
            finally
            {
                manager.classicMode = was;
            }
            Faction client = ClientOf(x.record);
            Expect(c, x.record.state == TributaryState.Held && client != null && client.ideos.PrimaryIdeo == mine, "the client does not share the colony's ideo in classic mode");
            Expect(c, manager.IdeosListForReading.Contains(mine) && colonists.All(kv => kv.Key.ideo?.Ideo == kv.Value), "a colonist lost an ideo, or the colony's ideo was removed");
            Tributaries.Release(x.record);
            Comp.clientFactionsCreated = x.created;
        }

        /// <summary>With ten ideos about, a new faction reuses one: nothing is removed, the reused one stays registered.</summary>
        private static void IdeologyReuse()
        {
            const string c = "ideology reuse branch";
            if (!Faith(c)) return;
            Case x = Start(c, t => t.Faction.ideos?.PrimaryIdeo != null);
            if (x == null) return;
            FactionDef def = Tributaries.ClientDefFor(x.old.def);
            using (FactionNaming.Scope(def))
                for (int i = 0; i < 10; i++) Find.IdeoManager.Add(IdeoGenerator.GenerateIdeo(Rebellion.IdeoParms(def)));
            var before = new HashSet<Ideo>(Find.IdeoManager.IdeosListForReading);
            Pump(x.record);
            Faction client = ClientOf(x.record);
            Expect(c, x.record.state == TributaryState.Held && client != null, "the transfer did not finish");
            Expect(c, before.All(i => Find.IdeoManager.IdeosListForReading.Contains(i)), "an ideo was removed");
            Expect(c, client != null && Find.IdeoManager.IdeosListForReading.Contains(client.ideos.PrimaryIdeo), "the client's faith is not registered");
            Tributaries.Release(x.record);
            Comp.clientFactionsCreated = x.created;
        }

        // ---- Cases: saves ------------------------------------------------------------------------------------

        /// <summary>A record written by hand: fields it lacks load as defaults (the fields of tribute and loyalty are read by the tribute migration check), and a state byte out of range reads as lost.</summary>
        private static void Migration()
        {
            const string c = "migration";
            if (Scribe.mode != LoadSaveMode.Inactive)
            {
                Skip(c, "a Scribe session is open");
                return;
            }
            string dir = Path.Combine(Path.GetTempPath(), "lw-tributary-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(dir);
            try
            {
                TributaryRecord a = Load(dir, "<tr_id>7</tr_id><tr_settlement>12</tr_settlement><tr_town>Oakhollow</tr_town><tr_state>1</tr_state><tr_rate>2</tr_rate><tr_accruedSilver>5.5</tr_accruedSilver>");
                Expect(c, a != null && a.id == 7 && a.settlementId == 12 && a.townName == "Oakhollow" && a.state == TributaryState.Held, "a record with fields of later steps did not load");
                Expect(c, a != null && a.stage == TransferStage.None && a.snapshot == DefeatSnapshot.Pending && a.snapshotTick == -1 && a.deedParts == 0 && a.failures == 0 && !a.resubmit && a.clientFactionId == -1 && a.heldSinceTicks == -1,
                    "the fields the record lacks did not load as defaults");
                TributaryRecord b = Load(dir, "<tr_id>8</tr_id><tr_state>99</tr_state><tr_stage>99</tr_stage><tr_snapshot>99</tr_snapshot>");
                Expect(c, b != null && b.state == TributaryState.Lost && b.stage == TransferStage.None && b.snapshot == DefeatSnapshot.Pending, "bytes out of range did not load as lost, none and pending");
                TributeMigration(dir);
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

        private static TributaryRecord Load(string dir, string body)
        {
            string file = Path.Combine(dir, "record.xml");
            File.WriteAllText(file, "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n<Block><rec Class=\"LivingWorld.TributaryRecord\">" + body + "</rec></Block>");
            TributaryRecord loaded = null;
            Scribe.loader.InitLoading(file);
            try
            {
                Scribe_Deep.Look(ref loaded, "rec");
            }
            finally
            {
                Scribe.loader.FinalizeLoading();
            }
            return loaded;
        }

        /// <summary>Every record's state, every id and counter: what the save must give back exactly.</summary>
        private static string Sign()
        {
            LivingWorldComponent c = Comp;
            var parts = c.tributaries.Select(r => $"{r.id}:{(int)r.state}:{(int)r.stage}:{(int)r.snapshot}:{r.snapshotTick}:{r.settlementId}:{r.oldFactionId}:{r.clientFactionId}:{r.resubmit}:{r.failures}:{r.deedParts}:{r.takenTicks}:{r.heldSinceTicks}:{r.endedTicks}:{r.reconquestWarId}:{r.chronicleId}:{r.townName}:{TributeSign(r)}");
            return string.Join("|", parts) + $"#{string.Join(",", c.clientFactionIds)}#{c.clientFactionsCreated}";
        }

        private static void BeforeSave()
        {
            saved = true;
            PrepareBoundary();
            signature = Sign();
            Comp.RebuildIndexes(seedMissing: false);
            Log.Message($"{Tag}before the save: {Comp.tributaries.Count} records ({string.Join(", ", Comp.tributaries.GroupBy(r => r.state).Select(g => g.Count() + " " + g.Key))}), {queue.Count} cases not run");
            if (queue.Count > 0) problems.Add($"{queue.Count} cases had not run when the game was saved");
            if (!Comp.tributaries.Any(r => r.state == TributaryState.Yielded && r.snapshot == DefeatSnapshot.Defeated && r.settlementId == waitingTownId)) problems.Add("the yielded town with a snapshot is not there to be saved");
            if (LivingWorldComponent.WorldObjectById(takenBackTownId) is Settlement town)
            {
                town.questTags?.Remove(TakenBackProtectionTag);
                if (takenBackQuestTagsWereNull && town.questTags?.Count == 0) town.questTags = null;
                takenBackGarrisonAtSave = town.GetComponent<CompSettlementLife>().garrison;
                Log.Message($"{Tag}saving reclaimed town {town.Name} (id {town.ID}) with garrison {takenBackGarrisonAtSave:G9}");
            }
        }

        private static void AfterReload()
        {
            LivingWorldComponent c = Comp;
            string after = Sign();
            Expect("round trip", after == signature, $"the tributary records changed over the save:\n before {signature}\n after  {after}");
            TakenBackAfterReload();
            TributaryRecord waiting = c.tributaries.FirstOrDefault(r => r.settlementId == waitingTownId && r.state == TributaryState.Yielded);
            var s = LivingWorldComponent.WorldObjectById(waitingTownId) as Settlement;
            if (waiting == null || s == null)
            {
                problems.Add("round trip: the waiting town's record or the town is gone after the load");
                return;
            }
            Tributaries.Tick(c, waiting);
            Expect("round trip", c.tributaries.Contains(waiting) && waiting.state == TributaryState.Yielded && waiting.snapshot == DefeatSnapshot.Defeated, "the waiting town did not keep waiting for its quest after the load");
            s.questTags.Remove("lwtest");
            Pump(waiting);
            Expect("round trip", waiting.state == TributaryState.Held && s.Faction == c.FactionById(waiting.clientFactionId), $"the town is {waiting.state} after the load and its quest ended");
            if (heldClientId >= 0 && c.FactionById(heldClientId) is Faction held) Expect("round trip", Tributaries.IsClient(held) && c.tributaries.Any(r => r.clientFactionId == heldClientId && r.state == TributaryState.Held), "the held client is not held after the load");
            if (releasedClientId >= 0 && c.FactionById(releasedClientId) is Faction rel)
                Expect("round trip", Tributaries.WasClient(rel) && !Tributaries.IsClient(rel) && SettlementOps.CanLoseLastTown(rel), "a released client is no longer a former client after the load");
            if (refusedRecordId >= 0) Expect("round trip", c.tributaries.Any(r => r.id == refusedRecordId && r.state == TributaryState.Refused), "the refused record is not refused after the load");
            CheckBoundary(c);
            roundTripChecked = true;
        }

        // ---- Cases: its wars (A5) ---------------------------------------------------------------------------------
        // The world is made to fit each case, never searched for one that does: a faction neutral to the colony at -70 (five short of hostile) or hostile to it, a foe of the
        // town's client, room for a band, are set up directly (the relations are set both ways, told to vanilla the way it tells a change, with no letter, on factions that have nothing on the ground),
        // and every relation a case touched, the garrisons and the colony's silver it set, and the wars it started, are put back or ended when the case is over. A fixture that cannot be made is a problem of the plan, not a skip.

        private static List<ChoiceLetter_TributaryWar> WarLetters(TributaryRecord r) =>
            Find.LetterStack.LettersListForReading.OfType<ChoiceLetter_TributaryWar>().Where(l => l.recordId == r.id).ToList();

        private static List<ChoiceLetter_TributaryThreat> ThreatLetters(TributaryRecord r) =>
            Find.LetterStack.LettersListForReading.OfType<ChoiceLetter_TributaryThreat>().Where(l => l.recordId == r.id).ToList();

        private static bool InStack(Letter l) => Find.LetterStack.LettersListForReading.Contains(l);

        /// <summary>How many letters were ever sent for a war (the archive keeps every one of them, in the stack or not).</summary>
        private static int Told(int warId) => Find.Archive.ArchivablesListForReading.Count(a => a is ChoiceLetter_TributaryWar l && l.warId == warId);

        /// <summary>What the game says on screen (a message the game already shows is not shown again, so a case clears them first).</summary>
        private static bool Said(TaggedString text) => AccessTools.StaticFieldRefAccess<List<Message>>(typeof(Messages), "liveMessages").Any(m => m.text == text.Resolve().CapitalizeFirst());

        private static void Discard(ChoiceLetter_TributaryWar l)
        {
            if (l == null) return;
            l.MarkAnswered();
            Find.LetterStack.RemoveLetter(l);
        }

        private static void Discard(ChoiceLetter_TributaryThreat l)
        {
            if (l == null) return;
            l.MarkAnswered();
            Find.LetterStack.RemoveLetter(l);
        }

        /// <summary>The ids of the wars the cases started (the world's own wars, and the one the transfer opened, are not theirs to end).</summary>
        private static readonly HashSet<int> warsStarted = new HashSet<int>();

        /// <summary>A war between two factions as the game starts one, kept for <see cref="Tidy"/>.</summary>
        private static War StartTestWar(Faction a, Faction b)
        {
            War w = Diplomacy.StartWar(Comp, a, b, "a test", ancient: false, announce: false);
            warsStarted.Add(w.id);
            return w;
        }

        /// <summary>What a case of the wars leaves on a record: no open letter, no answer or war remembered, none of the wars the cases started still going.</summary>
        private static void Tidy(TributaryRecord r)
        {
            foreach (ChoiceLetter_TributaryWar l in WarLetters(r)) Discard(l);
            foreach (ChoiceLetter_TributaryThreat l in ThreatLetters(r)) Discard(l);
            r.protectedUntilTick = r.abandonedUntilTick = r.lastThreatLetterTick = FactionState.Never;
            r.toldWars?.Clear();
            foreach (War w in Comp.wars.Where(w => w.Active && w.Involves(r.clientFactionId) && warsStarted.Contains(w.id)).ToList()) Diplomacy.EndWar(w, null);
            warsStarted.RemoveWhere(id => !Comp.wars.Any(w => w.id == id && w.Active));
        }

        // -- Relations a case sets, and puts back --

        private struct Rel
        {
            public int a, b, goodwill;
            public FactionRelationKind kind;
        }

        private static readonly List<Rel> relationsChanged = new List<Rel>();

        /// <summary>The ids of every letter the game held (stack and archive) when the first relation of a set was changed: a letter that came after is the relation changes' own.</summary>
        private static HashSet<int> lettersBefore;

        private static Faction ById(int id) => Find.FactionManager.AllFactionsListForReading.FirstOrDefault(f => f.loadID == id);

        /// <summary>
        /// Whether the faction has anything on the ground that a change of its relations would reach: a pawn of it (or held by it) on any map, a lord of it, a site of it. A faction like
        /// that is no fixture: vanilla moves its lords, jobs and attack targets when a relation changes, which putting the two fields back does not undo.
        /// </summary>
        private static bool Present(Faction f) =>
            Find.Maps.Any(m => m.mapPawns.AllPawns.Any(p => p.Faction == f || p.HostFaction == f) || m.lordManager.lords.Any(l => l.faction == f)) || Find.WorldObjects.Sites.Any(s => s.Faction == f);

        /// <summary>
        /// A relation set the way vanilla's own change does it (both sides' goodwill and kind, then each side told of its kind changing, which updates the attack targets of every map and
        /// moves the lords), with no letter: the colony is not told of a relation the fixtures changed.
        /// </summary>
        private static void SetRelation(Faction a, Faction b, FactionRelationKind kind, int goodwill)
        {
            FactionRelation ab = a.RelationWith(b), ba = b.RelationWith(a);
            FactionRelationKind wasA = ab.kind, wasB = ba.kind;
            ab.baseGoodwill = ba.baseGoodwill = goodwill;
            ab.kind = ba.kind = kind;
            if (wasA != kind) a.Notify_RelationKindChanged(b, wasA, canSendLetter: false, reason: null, GlobalTargetInfo.Invalid, out _);
            if (wasB != kind) b.Notify_RelationKindChanged(a, wasB, canSendLetter: false, reason: null, GlobalTargetInfo.Invalid, out _);
        }

        /// <summary>The relation of two factions set both ways through <see cref="SetRelation"/>; what it was is kept for <see cref="PutBack"/>.</summary>
        private static void Relate(Faction a, Faction b, FactionRelationKind kind, int goodwill)
        {
            FactionRelation ab = a.RelationWith(b);
            if (relationsChanged.Count == 0) lettersBefore = Letters().Select(l => l.ID).ToHashSet();
            relationsChanged.Add(new Rel { a = a.loadID, b = b.loadID, goodwill = ab.baseGoodwill, kind = ab.kind });
            SetRelation(a, b, kind, goodwill);
        }

        private static IEnumerable<Letter> Letters() => Find.LetterStack.LettersListForReading.Concat(Find.Archive.ArchivablesListForReading.OfType<Letter>());

        /// <summary>Every relation a case set, and the garrisons and the silver the fixtures changed, as they were.</summary>
        private static void PutBack()
        {
            PutBackRelations(0);
            PutBackGarrisons();
            PutBackSilver();
        }

        /// <summary>
        /// The relations as they were (and the colony's goodwill and wars with them, whatever vanilla did to them since), the last change undone first and told the way vanilla tells a
        /// change, down to <paramref name="keep"/> changes: what a part of a case set for itself. Letters the relation changes sent (the case's own answers can send them: a
        /// faction turned hostile says so) are taken from the stack and the archive, and the attack targets of every map must agree with who is hostile to whom.
        /// </summary>
        private static void PutBackRelations(int keep)
        {
            var touched = new HashSet<int>();
            for (int i = relationsChanged.Count - 1; i >= keep; i--)
            {
                Rel r = relationsChanged[i];
                Faction a = ById(r.a), b = ById(r.b);
                if (a == null || b == null) continue;
                SetRelation(a, b, r.kind, r.goodwill);
                touched.Add(r.a);
                touched.Add(r.b);
            }
            relationsChanged.RemoveRange(keep, relationsChanged.Count - keep);
            if (touched.Count > 0)
            {
                RemoveRelationLetters(touched);
                CheckHostilityAgrees(touched);
            }
            if (relationsChanged.Count == 0) lettersBefore = null;
        }

        /// <summary>The letters about these factions that came after the relations were first changed (a letter of this mod's wars is the case's own to answer and tidy).</summary>
        private static void RemoveRelationLetters(HashSet<int> factions)
        {
            if (lettersBefore == null) return;
            bool Sent(Letter l) => !lettersBefore.Contains(l.ID) && l.relatedFaction != null && factions.Contains(l.relatedFaction.loadID) && !(l is ChoiceLetter_TributaryWar) && !(l is ChoiceLetter_TributaryThreat);
            foreach (Letter l in Find.LetterStack.LettersListForReading.Where(Sent).ToList()) Find.LetterStack.RemoveLetter(l);
            foreach (Letter l in Find.Archive.ArchivablesListForReading.OfType<Letter>().Where(Sent).ToList()) Find.Archive.Remove(l);
        }

        /// <summary>The (faction, map) pairs the attack-target cache check judged, and those it skipped for want of a pawn of the faction (logged at the end of the run).</summary>
        private static int hostilityJudged, hostilitySkipped;

        /// <summary>
        /// After the relations are back: who is hostile to whom, and what the attack-target cache of every map holds, say the same for the pairs the fixtures change: a pawn of the colony
        /// and a faction touched, in both directions (the colony's pawns in the faction's hostile targets, the faction's pawns in the colony's), on the maps that faction has pawns on.
        /// </summary>
        private static void CheckHostilityAgrees(HashSet<int> factions)
        {
            Faction player = Faction.OfPlayer;
            foreach (int id in factions)
            {
                Faction f = ById(id);
                if (f == null) continue;
                if (f.HostileTo(player) != player.HostileTo(f))
                    problems.Add($"fixtures: {f.Name} and the colony disagree whether they are hostile after the relations were put back");
                if (f == player) continue;
                foreach (Map map in Find.Maps)
                {
                    // Vanilla fills a target's hostile-to-faction sets over the factions that exist when it registers, so a faction made later is missing from older targets: only the fixtures' own pairs are judged.
                    if (!map.mapPawns.AllPawnsSpawned.Any(p => p.Faction == f))
                    {
                        hostilitySkipped++;
                        continue;
                    }
                    hostilityJudged++;
                    Pawn wrong = map.mapPawns.AllPawnsSpawned.FirstOrDefault(p => p.Faction == player && map.attackTargetsCache.Debug_CheckIfInAllTargets(p)
                        && p.HostileTo(f) != map.attackTargetsCache.TargetsHostileToFaction(f).Contains(p));
                    Faction hostileTo = f;
                    if (wrong == null)
                    {
                        wrong = map.mapPawns.AllPawnsSpawned.FirstOrDefault(p => p.Faction == f && map.attackTargetsCache.Debug_CheckIfInAllTargets(p)
                            && p.HostileTo(player) != map.attackTargetsCache.TargetsHostileToColony.Contains(p));
                        hostileTo = player;
                    }
                    if (wrong == null) continue;
                    bool hostile = wrong.HostileTo(hostileTo), cached = map.attackTargetsCache.TargetsHostileToFaction(hostileTo).Contains(wrong);
                    problems.Add($"fixtures: after the relations were put back, {wrong.LabelShort} on {map} is {(hostile ? "hostile" : "not hostile")} to {hostileTo.Name} but the attack-target cache says {(cached ? "hostile" : "not hostile")}");
                }
            }
        }

        // -- Town state a case sets, and puts back --

        private static readonly Dictionary<int, float> garrisonsWas = new Dictionary<int, float>();
        private static readonly List<Thing> silverSetAside = new List<Thing>();
        private static readonly List<Thing> fixtureSilver = new List<Thing>();

        /// <summary>A town's garrison set; what it was is kept (the first time) for <see cref="PutBack"/>.</summary>
        private static void SetGarrison(CompSettlementLife life, float garrison)
        {
            int id = life.Settlement.ID;
            if (!garrisonsWas.ContainsKey(id)) garrisonsWas[id] = life.garrison;
            life.garrison = garrison;
        }

        private static void PutBackGarrisons()
        {
            foreach (KeyValuePair<int, float> was in garrisonsWas)
                if (LivingWorldComponent.WorldObjectById(was.Key) is Settlement s && s.GetComponent<CompSettlementLife>() is CompSettlementLife life) life.garrison = was.Value;
            garrisonsWas.Clear();
        }

        private static void PutBackSilver()
        {
            foreach (Thing stack in fixtureSilver)
                if (!stack.Destroyed) stack.Destroy();
            fixtureSilver.Clear();
            foreach (Thing stack in silverSetAside)
                if (!stack.Destroyed) stack.SetForbidden(false);
            silverSetAside.Clear();
        }

        /// <summary>The factions a case may use as the colony's neutral or hostile one: not the town's client or old masters, never a client, with goodwill to play with, no quest binding it to the colony, nothing of it on the ground (no raid, visitors or traders, no site).</summary>
        private static IEnumerable<Faction> Candidates(TributaryRecord r, Faction old)
        {
            Faction player = Faction.OfPlayer, client = ClientOf(r);
            return Find.FactionManager.AllFactionsListForReading.Where(f => !f.IsPlayer && FactionState.IsSimulated(f) && Diplomacy.Diplomatic(f) && f.HasGoodwill && !f.defeated && !f.def.permanentEnemy
                && f != old && f != client && !Tributaries.WasClient(f) && !QuestUtility.IsGoodwillLockedByQuest(player, f) && !Present(f)).OrderBy(f => f.loadID);
        }

        /// <summary>A faction the colony can be made the enemy of: neutral to the colony at -70 (five short of hostile). Null (and a problem): the world has none.</summary>
        private static Faction Neutral(string c, TributaryRecord r, Faction old)
        {
            Faction player = Faction.OfPlayer, f = Candidates(r, old).FirstOrDefault();
            if (f == null)
            {
                problems.Add($"{c}: the world has no faction the colony could be made neutral to (the case needs the enemy of a free town)");
                return null;
            }
            Relate(player, f, FactionRelationKind.Neutral, -70);
            if (f.HostileTo(player) || !player.CanChangeGoodwillFor(f, -1))
            {
                problems.Add($"{c}: {f.Name} could not be made neutral to the colony ({f.PlayerRelationKind}, goodwill {player.GoodwillWith(f)})");
                return null;
            }
            return f;
        }

        /// <summary>A faction at odds with the colony: hostile to it, set so. Null (and a problem): the world has none.</summary>
        private static Faction Hostile(string c, TributaryRecord r, Faction old)
        {
            Faction player = Faction.OfPlayer, f = Candidates(r, old).FirstOrDefault();
            if (f == null)
            {
                problems.Add($"{c}: the world has no faction to make hostile to the colony");
                return null;
            }
            Relate(player, f, FactionRelationKind.Hostile, -80);
            if (!f.HostileTo(player))
            {
                problems.Add($"{c}: {f.Name} could not be made hostile to the colony");
                return null;
            }
            return f;
        }

        /// <summary>A faction at war with the client that has a town able to send a band: the old masters when they have one (never <paramref name="not"/>), else another, made hostile to the client (nothing of it on the ground). False (and a problem): there is none.</summary>
        private static bool Foe(string c, TributaryRecord r, Settlement town, Faction old, out FactionState foe, out CompSettlementLife from, Faction not = null)
        {
            foe = null;
            from = null;
            Faction client = ClientOf(r);
            foreach (Faction f in Find.FactionManager.AllFactionsListForReading.Where(f => f != client && f != not && !f.IsPlayer && FactionState.IsSimulated(f) && !f.defeated && !Tributaries.WasClient(f) && !Present(f)).OrderBy(f => f == old ? 0 : 1).ThenBy(f => f.loadID))
            {
                FactionState fs = Comp.StateFor(f);
                CompSettlementLife source = fs?.settlements.FirstOrDefault(t => t.Active && t.Settlement.Faction == f && t.Settlement != town);
                if (source == null) continue;
                if (!f.HostileTo(client)) Relate(client, f, FactionRelationKind.Hostile, -80);
                foe = fs;
                from = source;
                return true;
            }
            problems.Add($"{c}: no faction with a town to send a band against the free town");
            return false;
        }

        /// <summary>Room in the party budget for <paramref name="n"/> more war bands. The setting as it was is returned, to be put back.</summary>
        private static int MakeRoom(int n)
        {
            LivingWorldSettings stored = LivingWorldMod.Stored;
            int was = stored.maxParties;
            stored.maxParties = Math.Max(was, WorldParty.All.Count + PartyBudget.ReservedForPlayer + n);
            return was;
        }

        /// <summary>Set aside spendable silver and put the case's own stacks on empty ground. <see cref="PutBackSilver"/> restores the original stacks in place.</summary>
        private static void SetColonySilver(Map colony, int amount)
        {
            PutBackSilver();
            foreach (Thing stack in colony.listerThings.ThingsOfDef(ThingDefOf.Silver))
            {
                if (!stack.Spawned || stack.IsForbidden(Faction.OfPlayer)) continue;
                silverSetAside.Add(stack);
                stack.SetForbidden(true);
            }
            int remaining = amount;
            foreach (IntVec3 cell in colony.AllCells)
            {
                if (remaining == 0) break;
                if (cell.Fogged(colony) || !cell.Standable(colony) || cell.GetThingList(colony).Count != 0) continue;
                Thing silver = ThingMaker.MakeThing(ThingDefOf.Silver);
                silver.stackCount = Math.Min(remaining, silver.def.stackLimit);
                silver.SetForbidden(false);
                fixtureSilver.Add(silver);
                if (!GenPlace.TryPlaceThing(silver, cell, colony, ThingPlaceMode.Direct)) break;
                remaining -= silver.stackCount;
            }
            int actual = Demands.ColonySilver(colony);
            if (remaining != 0 || actual != amount)
                throw new InvalidOperationException($"silver fixture on map {colony.uniqueID} needed {amount} silver at hand, found {actual} ({remaining} unplaced)");
        }

        private static ChoiceLetter_TributaryWar OpenWar(string c, TributaryRecord r, Faction enemy, out War war)
        {
            Faction client = Comp.FactionById(r.clientFactionId);
            war = StartTestWar(enemy, client);
            War w = war;
            ChoiceLetter_TributaryWar l = WarLetters(r).FirstOrDefault(k => k.warId == w.id);
            if (l == null) problems.Add($"{c}: no letter for a war between {client.Name} and {enemy.Name}");
            return l;
        }

        /// <summary>A band of the foe marching on the town, as the game launches one.</summary>
        private static WorldParty March(FactionState foe, CompSettlementLife from, CompSettlementLife target, float strength)
        {
            SetGarrison(from, 5000f);
            return Military.LaunchBand(Comp, foe, from, target, strength).party;
        }

        /// <summary>Both letter classes open on a held record, as the game could have them (a war with a neutral faction, a band marching on the town).</summary>
        private sealed class OpenLetters
        {
            public ChoiceLetter_TributaryWar war;
            public ChoiceLetter_TributaryThreat threat;
            public War warRecord;
            public WorldParty band;
        }

        /// <summary>Both letters, open. Null (and a problem): the fixture could not be made. The relations it set are for <see cref="PutBack"/>.</summary>
        private static OpenLetters OpenBoth(string c, TributaryRecord r, Settlement town, Faction old)
        {
            Faction third = Neutral(c, r, old);
            if (third == null || !Foe(c, r, town, old, out FactionState foe, out CompSettlementLife from)) return null;
            int maxParties = MakeRoom(1);
            try
            {
                if (!PartyBudget.CanLaunchNpc())
                {
                    problems.Add($"{c}: no room for a war band though the budget was raised (are the world parties off?)");
                    return null;
                }
                var o = new OpenLetters();
                Tidy(r);
                o.war = OpenWar(c, r, third, out o.warRecord);
                CompSettlementLife life = town.GetComponent<CompSettlementLife>();
                SetGarrison(life, 50f);
                o.band = March(foe, from, life, 400f);
                o.threat = ThreatLetters(r).FirstOrDefault(l => o.band != null && l.bandId == o.band.ID);
                if (o.threat == null) problems.Add($"{c}: no threat letter for a band on its way");
                return o.war != null && o.threat != null ? o : null;
            }
            finally
            {
                LivingWorldMod.Stored.maxParties = maxParties;
            }
        }

        /// <summary>A war with a neutral faction answered by standing with the town: the enemy of the town turns on the colony, nothing is asked of it before, and the town is steadier.</summary>
        private static void WarStandWith()
        {
            const string c = "wars: stand with";
            Case x = Fixture(c);
            if (x == null) return;
            Faction third = Neutral(c, x.record, x.old);
            if (third == null) return;
            Faction player = Faction.OfPlayer;
            int goodwill = player.GoodwillWith(third);
            try
            {
                TributaryRecord r = x.record;
                CompSettlementLife life = Life(x);
                int stood = Chronicle(LWChronicleDefOf.LW_TributaryStoodWith), aside = Chronicle(LWChronicleDefOf.LW_TributaryAbandoned);
                float term = Tributaries.UnrestTerm(life);
                ChoiceLetter_TributaryWar l = OpenWar(c, r, third, out War war);
                if (l == null) return;
                Expect(c, l.recordId == r.id && l.warId == war.id && l.enemyFactionId == third.loadID && !l.answered, "the letter does not name the town, the war and the enemy");
                Expect(c, l.TimeoutActive && Math.Abs(l.disappearAtTick - (Find.TickManager.TicksGame + 3 * GenDate.TicksPerDay)) <= 1 && !l.CanDismissWithRightClick, "the letter does not last three days, or can be dismissed with a click");
                Expect(c, !third.HostileTo(player) && player.GoodwillWith(third) == goodwill && r.protectedUntilTick == FactionState.Never && r.abandonedUntilTick == FactionState.Never, "the war changed something before the colony answered");
                Expect(c, Math.Abs(Tributaries.UnrestTerm(life) - term) < 0.0001f, "the unrest target moved before the colony answered");
                // The hook called again for the same war (a replay): one letter for it, however often.
                Tributaries.Notify_WarStarted(Comp, war);
                Expect(c, WarLetters(r).Count(k => k.warId == war.id) == 1 && Told(war.id) == 1, $"{Told(war.id)} letters for one war after the hook was called twice");
                List<DiaOption> options = l.Choices.ToList();
                Expect(c, options.Count == 3 && !options[0].disabled && !options[1].disabled, $"{options.Count} options, the first two open");
                options[0].action();
                Expect(c, third.HostileTo(player), $"the enemy is {third.PlayerRelationKind} to the colony after it stood with the town");
                Expect(c, Math.Abs(r.protectedUntilTick - (SimClock.Now + 60 * GenDate.TicksPerDay)) <= 1 && r.abandonedUntilTick == FactionState.Never, $"protected until {r.protectedUntilTick}, abandoned until {r.abandonedUntilTick}");
                Expect(c, Chronicle(LWChronicleDefOf.LW_TributaryStoodWith) == stood + 1, "standing with the town was not chronicled exactly once");
                Expect(c, Math.Abs(Tributaries.UnrestTerm(life) - (term + Tuning.T.tributaryProtectedTerm)) < 0.0001f, $"the unrest target moved by {Tributaries.UnrestTerm(life) - term:F3}, the protected term is {Tuning.T.tributaryProtectedTerm}");
                Expect(c, l.answered && !InStack(l), "the letter was not answered and removed");
                // The war is told once even when the letter is gone: a replay says nothing, sends nothing, records nothing more (the enemy is the colony's now: a replay without the memory would say so).
                Messages.Clear();
                Tributaries.Notify_WarStarted(Comp, war);
                Expect(c, WarLetters(r).Count == 0 && Told(war.id) == 1 && !Said("LW_TributaryWar_Enemy".Translate(r.townName, third.Name)), "the hook called again after the letter was answered told of the war again");
                Expect(c, Chronicle(LWChronicleDefOf.LW_TributaryStoodWith) == stood + 1 && Chronicle(LWChronicleDefOf.LW_TributaryAbandoned) == aside, "a replay of the hook was chronicled");
            }
            finally
            {
                Tidy(x.record);
                PutBack();
            }
        }

        /// <summary>Standing aside, by the click and by the letter leaving unanswered (which counts only while the war goes on): the town's people resent it, the enemy is left alone.</summary>
        private static void WarStandAside()
        {
            const string c = "wars: stand aside";
            Case x = Fixture(c);
            if (x == null) return;
            Faction third = Neutral(c, x.record, x.old);
            if (third == null) return;
            Faction player = Faction.OfPlayer;
            int goodwill = player.GoodwillWith(third);
            try
            {
                TributaryRecord r = x.record;
                CompSettlementLife life = Life(x);
                int aside = Chronicle(LWChronicleDefOf.LW_TributaryAbandoned);
                float term = Tributaries.UnrestTerm(life);
                ChoiceLetter_TributaryWar l = OpenWar(c, r, third, out _);
                if (l == null) return;
                l.Choices.ToList()[1].action();
                Expect(c, Math.Abs(r.abandonedUntilTick - (SimClock.Now + 60 * GenDate.TicksPerDay)) <= 1 && r.protectedUntilTick == FactionState.Never, $"abandoned until {r.abandonedUntilTick}, protected until {r.protectedUntilTick}");
                Expect(c, Chronicle(LWChronicleDefOf.LW_TributaryAbandoned) == aside + 1, "standing aside was not chronicled exactly once");
                Expect(c, !third.HostileTo(player) && player.GoodwillWith(third) == goodwill, "standing aside changed the colony's goodwill with the enemy");
                Expect(c, Math.Abs(Tributaries.UnrestTerm(life) - (term + Tuning.T.tributaryAbandonedTerm)) < 0.0001f, $"the unrest target moved by {Tributaries.UnrestTerm(life) - term:F3}, the abandoned term is {Tuning.T.tributaryAbandonedTerm}");
                Expect(c, l.answered && !InStack(l), "the letter was not answered and removed");
                // Unanswered while the war goes on: the colony stands aside.
                Tidy(r);
                ChoiceLetter_TributaryWar timed = OpenWar(c, r, third, out _);
                if (timed == null) return;
                Find.LetterStack.RemoveLetter(timed);
                Expect(c, Math.Abs(r.abandonedUntilTick - (SimClock.Now + 60 * GenDate.TicksPerDay)) <= 1 && timed.answered, "a letter that left unanswered did not stand aside");
                Expect(c, Chronicle(LWChronicleDefOf.LW_TributaryAbandoned) == aside + 2 && !third.HostileTo(player), "the colony standing aside by default was not chronicled once, or made an enemy");
                // Unanswered after the war ended: nothing.
                Tidy(r);
                ChoiceLetter_TributaryWar moot = OpenWar(c, r, third, out War over);
                if (moot == null) return;
                Diplomacy.EndWar(over, null);
                Find.LetterStack.RemoveLetter(moot);
                Expect(c, r.abandonedUntilTick == FactionState.Never && moot.answered && Chronicle(LWChronicleDefOf.LW_TributaryAbandoned) == aside + 2, "a letter for a war that was over stood aside when it left");
            }
            finally
            {
                Tidy(x.record);
                PutBack();
            }
        }

        /// <summary>
        /// An answer counts once: a second click on the same option, or the other option of a second dialog, does nothing; a letter that is answered or archived
        /// offers only to be closed (an archived one never gets its actions back).
        /// </summary>
        private static void WarAnswersOnce()
        {
            const string c = "wars: answers count once";
            Case x = Fixture(c);
            if (x == null) return;
            Faction third = Neutral(c, x.record, x.old);
            if (third == null) return;
            Faction player = Faction.OfPlayer;
            try
            {
                TributaryRecord r = x.record;
                ChoiceLetter_TributaryWar l = OpenWar(c, r, third, out _);
                if (l == null) return;
                int stood = Chronicle(LWChronicleDefOf.LW_TributaryStoodWith), aside = Chronicle(LWChronicleDefOf.LW_TributaryAbandoned);
                List<DiaOption> options = l.Choices.ToList();
                options[0].action();
                int goodwillAfter = player.GoodwillWith(third), until = r.protectedUntilTick;
                Expect(c, third.HostileTo(player) && until != FactionState.Never && Chronicle(LWChronicleDefOf.LW_TributaryStoodWith) == stood + 1, "the first answer did not stand with the town (the case cannot tell)");
                options[0].action();
                Expect(c, player.GoodwillWith(third) == goodwillAfter && r.protectedUntilTick == until && Chronicle(LWChronicleDefOf.LW_TributaryStoodWith) == stood + 1, "a second click on the same option did something");
                options[1].action();
                Expect(c, r.abandonedUntilTick == FactionState.Never && Chronicle(LWChronicleDefOf.LW_TributaryAbandoned) == aside, "the other option of a second dialog stood aside after the colony stood with the town");
                List<DiaOption> reopened = l.Choices.ToList();
                Expect(c, reopened.Count == 1 && l.ArchivedOnly, $"an answered letter offers {reopened.Count} options");
                // Answered, still in the stack: only Close. (The enemy is hostile to the colony now: it is made neutral again for the next war, or the war would only be a message.)
                Tidy(r);
                Relate(player, third, FactionRelationKind.Neutral, -70);
                ChoiceLetter_TributaryWar open = OpenWar(c, r, third, out _);
                if (open == null) return;
                open.MarkAnswered();
                Expect(c, InStack(open) && open.Choices.Count() == 1, "a letter answered but still in the stack offers more than Close");
                // Archived and never answered (a letter that was not in the stack): only Close, whatever the record says.
                var archived = (ChoiceLetter_TributaryWar)LetterMaker.MakeLetter(LWLetterDefOf.LW_TributaryWar);
                archived.recordId = r.id;
                archived.enemyFactionId = third.loadID;
                Expect(c, archived.ArchivedOnly && !archived.answered && archived.Choices.Count() == 1, "an archived letter offers more than Close");
                var threat = (ChoiceLetter_TributaryThreat)LetterMaker.MakeLetter(LWLetterDefOf.LW_TributaryThreat);
                threat.recordId = r.id;
                Expect(c, threat.ArchivedOnly && threat.Choices.Count() == 1, "an archived threat letter offers more than Close");
                threat.MarkAnswered();
                Expect(c, threat.Choices.Count() == 1, "an answered threat letter offers more than Close");
            }
            finally
            {
                Tidy(x.record);
                PutBack();
            }
        }

        /// <summary>An enemy a quest ties to the colony cannot be made its enemy: the option says why and is disabled; forced anyway, nothing is recorded; standing aside still works.</summary>
        private static void WarQuestLocked()
        {
            const string c = "wars: quest-locked enemy";
            Case x = Fixture(c);
            if (x == null) return;
            Faction third = Neutral(c, x.record, x.old);
            if (third == null) return;
            Faction player = Faction.OfPlayer;
            Quest quest = null;
            try
            {
                TributaryRecord r = x.record;
                try
                {
                    quest = LockPair(player, third);
                }
                catch (Exception e)
                {
                    problems.Add($"{c}: the quest lock could not be made: {e.GetType().Name}: {e.Message}");
                    return;
                }
                Expect(c, QuestUtility.IsGoodwillLockedByQuest(player, third), "the quest lock does not hold (the case cannot tell)");
                int stood = Chronicle(LWChronicleDefOf.LW_TributaryStoodWith), aside = Chronicle(LWChronicleDefOf.LW_TributaryAbandoned);
                ChoiceLetter_TributaryWar l = OpenWar(c, r, third, out _);
                if (l == null) return;
                List<DiaOption> options = l.Choices.ToList();
                Expect(c, options[0].disabled && options[0].disabledReason == "LW_TributaryWar_CannotStand".Translate(third.Name).Resolve(), $"the option to stand with the town is {(options[0].disabled ? "disabled with '" + options[0].disabledReason + "'" : "open")}");
                Expect(c, !options[1].disabled, "the option to stand aside is disabled too");
                // Forced past the disabled option: nothing is recorded.
                Messages.Clear();
                Tributaries.StandWith(l);
                Expect(c, !third.HostileTo(player) && r.protectedUntilTick == FactionState.Never && Chronicle(LWChronicleDefOf.LW_TributaryStoodWith) == stood, "standing with the town was recorded though the enemy could not be made one");
                Expect(c, Said("LW_TributaryWar_Refused".Translate(third.Name, r.townName)), "the refusal was not said");
                Expect(c, l.answered, "the letter is still open after the refusal");
                Tidy(r);
                ChoiceLetter_TributaryWar again = OpenWar(c, r, third, out _);
                if (again == null) return;
                again.Choices.ToList()[1].action();
                Expect(c, r.abandonedUntilTick != FactionState.Never && Chronicle(LWChronicleDefOf.LW_TributaryAbandoned) == aside + 1, "the colony could not stand aside from a locked enemy");
            }
            finally
            {
                if (quest != null) Find.QuestManager.Remove(quest);
                Tidy(x.record);
                PutBack();
            }
        }

        /// <summary>A click after the world moved on does nothing but say so: the war ended, the setting is off, the enemy is defeated, the town is no longer held.</summary>
        private static void WarNoLongerApplies()
        {
            const string c = "wars: no longer applies";
            Case x = Fixture(c);
            if (x == null) return;
            Faction third = Neutral(c, x.record, x.old);
            if (third == null) return;
            Faction player = Faction.OfPlayer;
            int goodwill = player.GoodwillWith(third);
            LivingWorldSettings stored = LivingWorldMod.Stored;
            bool setting = stored.tributaries;
            try
            {
                TributaryRecord r = x.record;
                int stood = Chronicle(LWChronicleDefOf.LW_TributaryStoodWith), aside = Chronicle(LWChronicleDefOf.LW_TributaryAbandoned);
                void Unchanged(string what, ChoiceLetter_TributaryWar l)
                {
                    Expect(c, !third.HostileTo(player) && player.GoodwillWith(third) == goodwill && r.protectedUntilTick == FactionState.Never && r.abandonedUntilTick == FactionState.Never, what + ": something changed");
                    Expect(c, Chronicle(LWChronicleDefOf.LW_TributaryStoodWith) == stood && Chronicle(LWChronicleDefOf.LW_TributaryAbandoned) == aside, what + ": something was chronicled");
                    Expect(c, l.answered, what + ": the letter is still open");
                }
                // The war ended before the click (the dialog was open).
                ChoiceLetter_TributaryWar l1 = OpenWar(c, r, third, out War war);
                if (l1 == null) return;
                List<DiaOption> options = l1.Choices.ToList();
                Diplomacy.EndWar(war, null);
                Messages.Clear();
                options[0].action();
                Expect(c, Said("LW_Letter_NoLongerApplies".Translate()), "no word that the war was over");
                Unchanged("a concluded war", l1);
                Tidy(r);
                // The setting is off at the click, and when the letter leaves.
                ChoiceLetter_TributaryWar l2 = OpenWar(c, r, third, out _);
                ChoiceLetter_TributaryWar l3 = OpenWar(c, r, third, out _);
                if (l2 == null || l3 == null) return;
                List<DiaOption> open2 = l2.Choices.ToList();
                stored.tributaries = false;
                open2[0].action();
                Find.LetterStack.RemoveLetter(l3);
                stored.tributaries = setting;
                Unchanged("the setting off", l2);
                Unchanged("the setting off (the letter left)", l3);
                Tidy(r);
                // The enemy was defeated before the click (the dialog was open), and before the letter left.
                ChoiceLetter_TributaryWar l5 = OpenWar(c, r, third, out _);
                ChoiceLetter_TributaryWar l6 = OpenWar(c, r, third, out _);
                if (l5 == null || l6 == null) return;
                List<DiaOption> open5 = l5.Choices.ToList();
                third.defeated = true;
                try
                {
                    open5[1].action();
                    Find.LetterStack.RemoveLetter(l6);
                }
                finally
                {
                    third.defeated = false;
                }
                Unchanged("an enemy that was defeated", l5);
                Unchanged("an enemy that was defeated (the letter left)", l6);
                Tidy(r);
                // The enemy was defeated and is gone (the letter keeps its id, not the faction).
                ChoiceLetter_TributaryWar l4 = OpenWar(c, r, third, out _);
                if (l4 == null) return;
                l4.enemyFactionId = -12345;
                l4.Choices.ToList()[1].action();
                Unchanged("an enemy that is gone", l4);
            }
            finally
            {
                third.defeated = false;
                stored.tributaries = setting;
                Tidy(x.record);
                PutBack();
            }
            // The town is not held any more.
            Case y = HeldTown(c + " (released)");
            if (y == null) return;
            try
            {
                Faction other = Neutral(c + " (released)", y.record, y.old);
                if (other == null) return;
                int stood = Chronicle(LWChronicleDefOf.LW_TributaryStoodWith), gw = player.GoodwillWith(other);
                ChoiceLetter_TributaryWar l = OpenWar(c, y.record, other, out _);
                if (l == null) return;
                List<DiaOption> options = l.Choices.ToList();
                Tributaries.Release(y.record);
                options[0].action();
                Expect(c, !other.HostileTo(player) && player.GoodwillWith(other) == gw && y.record.protectedUntilTick == FactionState.Never && Chronicle(LWChronicleDefOf.LW_TributaryStoodWith) == stood && l.answered, "a town that was released was stood with");
            }
            finally
            {
                Tidy(y.record);
                PutBack();
                Finish(y);
            }
        }

        /// <summary>
        /// Letters answered after the world moved under them, before any reconcile (it runs every 250 ticks, and a capture does not touch the record): the town changed
        /// hands, its client turned on the colony, its client was defeated. Both letters, every answer and a letter that leaves unanswered: "no longer applies", nothing
        /// charged, recorded or granted.
        /// </summary>
        private static void WarStaleClient()
        {
            const string c = "wars: stale client";
            Case x = Fixture(c);
            if (x == null) return;
            LivingWorldSettings stored = LivingWorldMod.Stored;
            int maxParties = MakeRoom(4);
            var bands = new List<WorldParty>();
            Faction client = ClientOf(x.record), player = Faction.OfPlayer;
            void Undo()
            {
                if (x.town.Faction != client) x.town.SetFaction(client);
                client.defeated = false;
                PutBack();
                foreach (WorldParty p in bands) if (p != null && !p.Destroyed) p.Destroy();
                bands.Clear();
                Tidy(x.record);
            }
            try
            {
                TributaryRecord r = x.record;
                CompSettlementLife life = Life(x);
                Map colony = ColonyOf(x);
                string[] kinds = { "the town changed hands", "the client turned on the colony", "the client was defeated" };
                for (int k = 0; k < kinds.Length; k++)
                {
                    string what = $"{c} ({kinds[k]})";
                    OpenLetters o = OpenBoth(what, r, x.town, x.old);
                    if (o == null) return;
                    bands.Add(o.band);
                    Faction enemy = Comp.FactionById(o.war.enemyFactionId);
                    ChoiceLetter_TributaryWar aside = OpenWar(what, r, enemy, out _), leaving = OpenWar(what, r, enemy, out _);
                    if (aside == null || leaving == null) return;
                    // Every dialog is open before the world moves.
                    SetColonySilver(colony, o.threat.price + 100);
                    List<DiaOption> standWith = o.war.Choices.ToList(), standAside = aside.Choices.ToList(), pay = o.threat.Choices.ToList();
                    int stood = Chronicle(LWChronicleDefOf.LW_TributaryStoodWith), abandoned = Chronicle(LWChronicleDefOf.LW_TributaryAbandoned), silver = Demands.ColonySilver(colony), goodwill = player.GoodwillWith(enemy);
                    float garrison = life.garrison;
                    if (pay[0].disabled)
                    {
                        problems.Add($"{what}: paying before the world moved is disabled: {pay[0].disabledReason}");
                        return;
                    }
                    // The world moves under the letters.
                    if (k == 0) x.town.SetFaction(x.old);
                    else if (k == 1) Relate(player, client, FactionRelationKind.Hostile, -80);
                    else client.defeated = true;
                    Expect(what, r.state == TributaryState.Held && Tributaries.RecordById(r.id) == r, "the record was reconciled before the answers (the case cannot tell)");
                    Expect(what, Tributaries.CannotPayDefenders(o.threat) == "LW_Letter_NoLongerApplies".Translate().Resolve(), "paying for defenders is open for a town that is not the colony's free town");
                    Messages.Clear();
                    standWith[0].action();
                    Expect(what, Said("LW_Letter_NoLongerApplies".Translate()), "standing with a town that is not the colony's free town gave no word that it no longer applies");
                    Messages.Clear();
                    standAside[1].action();
                    Expect(what, Said("LW_Letter_NoLongerApplies".Translate()), "standing aside from a town that is not the colony's free town gave no word that it no longer applies");
                    Messages.Clear();
                    pay[0].action();
                    Expect(what, Said("LW_Letter_NoLongerApplies".Translate()), "paying for the defenders of a town that is not the colony's free town gave no word that it no longer applies");
                    Expect(what, !enemy.HostileTo(player) && player.GoodwillWith(enemy) == goodwill && r.protectedUntilTick == FactionState.Never && r.abandonedUntilTick == FactionState.Never, "an answer changed the colony's standing or the town's protection");
                    Expect(what, Chronicle(LWChronicleDefOf.LW_TributaryStoodWith) == stood && Chronicle(LWChronicleDefOf.LW_TributaryAbandoned) == abandoned, "an answer was chronicled");
                    Expect(what, Demands.ColonySilver(colony) == silver && Math.Abs(life.garrison - garrison) < 0.01f, $"defenders were paid for: {silver - Demands.ColonySilver(colony)} silver taken, the garrison moved by {life.garrison - garrison:F1}");
                    Expect(what, o.war.answered && aside.answered && o.threat.answered && !InStack(o.war) && !InStack(aside) && !InStack(o.threat), "a letter is still open after its answer");
                    // A letter that leaves unanswered stands aside for no town that is not the colony's.
                    Find.LetterStack.RemoveLetter(leaving);
                    Expect(what, leaving.answered && r.abandonedUntilTick == FactionState.Never && Chronicle(LWChronicleDefOf.LW_TributaryAbandoned) == abandoned, "a letter that left unanswered stood aside for a town that is not the colony's");
                    Undo();
                }
            }
            finally
            {
                Undo();
                stored.maxParties = maxParties;
            }
        }

        /// <summary>
        /// Two free towns at war, or an enemy the colony has already (a permanent one included): a message, no letter, no terms; said once for a war, however often the hook is called.
        /// </summary>
        private static void WarMessagesOnly()
        {
            const string c = "wars: messages only";
            Case x = Fixture(c);
            if (x == null) return;
            Faction player = Faction.OfPlayer;
            Case y = HeldTown(c + " (second town)");
            try
            {
                TributaryRecord r = x.record;
                if (y != null)
                {
                    int before = WarLetters(r).Count + WarLetters(y.record).Count;
                    Messages.Clear();
                    War both = StartTestWar(ClientOf(r), ClientOf(y.record));
                    Expect(c, WarLetters(r).Count + WarLetters(y.record).Count == before, "two free towns at war sent a letter");
                    Expect(c, Said("LW_TributaryWar_Both".Translate(r.townName, y.record.townName)), "no message that two free towns are at war");
                    Expect(c, r.protectedUntilTick == FactionState.Never && r.abandonedUntilTick == FactionState.Never && y.record.protectedUntilTick == FactionState.Never && y.record.abandonedUntilTick == FactionState.Never, "a war between two free towns set terms");
                    Messages.Clear();
                    Tributaries.Notify_WarStarted(Comp, both);
                    Expect(c, !Said("LW_TributaryWar_Both".Translate(r.townName, y.record.townName)), "a war between two free towns was said again when the hook was called again");
                    Diplomacy.EndWar(both, null);
                }
                // An enemy of the colony's already.
                Faction hostile = Hostile(c, r, x.old);
                if (hostile != null)
                {
                    int before = WarLetters(r).Count;
                    Messages.Clear();
                    War w = StartTestWar(hostile, ClientOf(r));
                    Expect(c, WarLetters(r).Count == before && r.abandonedUntilTick == FactionState.Never, "a war with an enemy of the colony's sent a letter or set terms");
                    Expect(c, Said("LW_TributaryWar_Enemy".Translate(r.townName, hostile.Name)), "no message that the free town's enemy is the colony's already");
                    Messages.Clear();
                    Tributaries.Notify_WarStarted(Comp, w);
                    Expect(c, !Said("LW_TributaryWar_Enemy".Translate(r.townName, hostile.Name)), "a war with the colony's enemy was said again when the hook was called again");
                    Diplomacy.EndWar(w, null);
                }
                Faction pirates = Find.FactionManager.AllFactionsListForReading.FirstOrDefault(f => f.def.permanentEnemy && !f.defeated && f.HostileTo(player));
                if (pirates == null) Log.Message(Tag + "wars: no permanent enemy in the world (skipped)");
                else
                {
                    int before = WarLetters(r).Count;
                    Messages.Clear();
                    War w = StartTestWar(pirates, ClientOf(r));
                    Expect(c, WarLetters(r).Count == before && r.abandonedUntilTick == FactionState.Never, "a war with a permanent enemy of the colony's sent a letter or set terms");
                    Expect(c, Said("LW_TributaryWar_Enemy".Translate(r.townName, pirates.Name)), "no message that the free town's enemy is the colony's already (a permanent enemy)");
                    Diplomacy.EndWar(w, null);
                }
            }
            finally
            {
                PutBack();
                Tidy(x.record);
                if (y != null)
                {
                    Tidy(y.record);
                    Finish(y);
                }
            }
        }

        /// <summary>
        /// A war band launched against a held town: a letter with the defenders it needs and their price, at most one for a town in five days; paying takes the colony's
        /// silver and adds the defenders once; the letter lapses (no charge) when the band is gone, turned back or sent elsewhere, for paying and for leaving them alike; a
        /// battle with no room for a band sends none. A band the colony hired never threatens its own free town.
        /// </summary>
        private static void WarThreat()
        {
            const string c = "wars: threat letter";
            Case x = Fixture(c);
            if (x == null) return;
            LivingWorldSettings stored = LivingWorldMod.Stored;
            int maxParties = MakeRoom(24);
            var bands = new List<WorldParty>();
            Faction client = ClientOf(x.record);
            try
            {
                TributaryRecord r = x.record;
                CompSettlementLife life = Life(x);
                Map colony = ColonyOf(x);
                Tidy(r);
                if (!Foe(c, r, x.town, x.old, out FactionState foe, out CompSettlementLife from)) return;
                if (!PartyBudget.CanLaunchNpc())
                {
                    problems.Add($"{c}: no room for a war band though the budget was raised (are the world parties off?)");
                    return;
                }
                const float strength = 400f;
                life.population = 300f;
                SetGarrison(life, 50f);
                WorldParty first = March(foe, from, life, strength);
                if (first == null)
                {
                    problems.Add($"{c}: no band was launched");
                    return;
                }
                bands.Add(first);
                List<ChoiceLetter_TributaryThreat> letters = ThreatLetters(r);
                Expect(c, letters.Count == 1 && r.lastThreatLetterTick == SimClock.Now, $"{letters.Count} letters for a band marching on a held town");
                if (letters.Count != 1) return;
                ChoiceLetter_TributaryThreat l = letters[0];
                float target = SettlementEconomy.TargetGarrison(life, Comp.StateFor(client));
                float needed = Mathf.Clamp(1.2f * strength - (50f + 10f) * life.Tier.fortification, Mathf.Min(100f, target), target);
                int price = Mathf.Max(50, Mathf.RoundToInt(needed * Tuning.T.tributaryDefenderSilverPerPoint / 50f) * 50);
                Expect(c, l.bandId == first.ID && Math.Abs(l.needed - needed) < 0.01f && l.price == price, $"the letter asks {l.needed:F1} defenders for {l.price} silver, expected {needed:F1} for {price}");
                Expect(c, l.TimeoutActive && l.disappearAtTick - Find.TickManager.TicksGame >= 2500 && !l.CanDismissWithRightClick, "the letter does not last as long as the band's march (and an hour at least), or can be dismissed with a click");
                HireAgainstFreeTown(c, x);
                // One letter for a town in five days, whatever bands come.
                r.lastThreatLetterTick = SimClock.Now - 5 * GenDate.TicksPerDay + 1;
                bands.Add(March(foe, from, life, strength));
                Expect(c, ThreatLetters(r).Count == 1, "a second band within five days sent a second letter");
                r.lastThreatLetterTick = SimClock.Now - 5 * GenDate.TicksPerDay;
                bands.Add(March(foe, from, life, strength));
                Expect(c, ThreatLetters(r).Count == 2, $"{ThreatLetters(r).Count} letters five days after the first");
                foreach (ChoiceLetter_TributaryThreat extra in ThreatLetters(r).Where(k => k != l)) Discard(extra);
                // The defenders asked of a town that needs few: never more than its faction would keep, never less than a token force if it keeps more.
                life.population = 20f;
                r.lastThreatLetterTick = FactionState.Never;
                bands.Add(March(foe, from, life, strength));
                float small = SettlementEconomy.TargetGarrison(life, Comp.StateFor(client));
                ChoiceLetter_TributaryThreat tiny = ThreatLetters(r).FirstOrDefault(k => k != l);
                Expect(c, tiny != null && tiny.needed <= small + 0.01f && tiny.needed >= Mathf.Min(100f, small) - 0.01f && tiny.price >= 50, $"a town with a target garrison of {small:F1} is asked {tiny?.needed:F1} defenders for {tiny?.price}");
                Discard(tiny);
                life.population = 300f;
                // The silver: not at hand, then at hand.
                SetColonySilver(colony, 0);
                List<DiaOption> options = l.Choices.ToList();
                Expect(c, options.Count == 3 && options[0].disabled && options[0].disabledReason == "LW_TributaryThreat_NoSilver".Translate(l.price).Resolve(), "paying for defenders with no silver at hand is not disabled for it");
                SetColonySilver(colony, 2 * l.price);
                options = l.Choices.ToList();
                if (options[0].disabled)
                {
                    problems.Add($"{c}: paying for defenders with the silver at hand is disabled: {options[0].disabledReason}");
                    return;
                }
                int stores = Demands.ColonySilver(colony);
                float garrison = life.garrison;
                r.protectedUntilTick = SimClock.Now + 50 * GenDate.TicksPerDay;
                options[0].action();
                int silverAfterFirst = Demands.ColonySilver(colony);
                float garrisonAfterFirst = life.garrison;
                Expect(c, stores - silverAfterFirst == l.price, $"{stores - silverAfterFirst} silver was taken, the price was {l.price}");
                Expect(c, Math.Abs(garrisonAfterFirst - (garrison + l.needed)) < 0.01f, $"the garrison is {garrisonAfterFirst:F1}, expected {garrison + l.needed:F1}");
                Expect(c, r.protectedUntilTick == SimClock.Now + 50 * GenDate.TicksPerDay && l.answered && !InStack(l), "an answer shortened the protection that was longer already, or the letter is still open");
                options[0].action();
                int silverAfterSecond = Demands.ColonySilver(colony);
                Expect(c, silverAfterSecond == silverAfterFirst && life.garrison == garrisonAfterFirst,
                    $"the second click changed silver from {silverAfterFirst} to {silverAfterSecond} or garrison from {garrisonAfterFirst:F1} to {life.garrison:F1}");
                r.protectedUntilTick = FactionState.Never;
                // Defenders paid for where nothing protected the town: it is protected for the days they were bought for.
                r.lastThreatLetterTick = FactionState.Never;
                WorldParty fresh = March(foe, from, life, strength);
                bands.Add(fresh);
                ChoiceLetter_TributaryThreat paid = ThreatLetters(r).FirstOrDefault(k => fresh != null && k.bandId == fresh.ID);
                if (paid == null) problems.Add($"{c}: no letter for the band whose defenders were paid for");
                else
                {
                    SetColonySilver(colony, paid.price + 100);
                    paid.Choices.ToList()[0].action();
                    Expect(c, paid.answered && Math.Abs(r.protectedUntilTick - (SimClock.Now + 30 * GenDate.TicksPerDay)) <= 1, $"paid defenders protect the town until {r.protectedUntilTick}, expected {SimClock.Now + 30 * GenDate.TicksPerDay}");
                    r.protectedUntilTick = FactionState.Never;
                }
                // The band is gone, turned back or sent elsewhere before the click: no charge, and a word that it no longer applies, whichever answer is clicked.
                Settlement elsewhere = Find.WorldObjects.Settlements.FirstOrDefault(t => t != x.town && t.Faction != null && !t.Faction.IsPlayer);
                string[] fates = { "destroyed", "turned back", "sent elsewhere" };
                for (int i = 0; i < fates.Length; i++)
                {
                    if (i == 2 && elsewhere == null) break;
                    for (int click = 0; click < 2; click++)
                    {
                        string what = $"a band that was {fates[i]}, {(click == 0 ? "paying" : "leaving them to it")}";
                        r.lastThreatLetterTick = FactionState.Never;
                        WorldParty band = March(foe, from, life, strength);
                        bands.Add(band);
                        ChoiceLetter_TributaryThreat lapsing = ThreatLetters(r).FirstOrDefault(k => band != null && k.bandId == band.ID);
                        if (lapsing == null)
                        {
                            problems.Add($"{c}: no letter for {what}");
                            continue;
                        }
                        SetColonySilver(colony, lapsing.price + 100);
                        List<DiaOption> dialog = lapsing.Choices.ToList();
                        if (i == 0) band.Destroy();
                        else if (i == 1) band.TurnBack();
                        else band.Retarget(elsewhere);
                        stores = Demands.ColonySilver(colony);
                        garrison = life.garrison;
                        Messages.Clear();
                        dialog[click].action();
                        Expect(c, Demands.ColonySilver(colony) == stores && Math.Abs(life.garrison - garrison) < 0.01f && r.protectedUntilTick == FactionState.Never, $"defenders were paid for against {what}");
                        Expect(c, lapsing.answered && Said("LW_Letter_NoLongerApplies".Translate()), $"the letter for {what} is open, or gave no word");
                    }
                }
                // Leaving them to it while the letter holds: nothing changes, and it is no word of "no longer applies".
                r.lastThreatLetterTick = FactionState.Never;
                WorldParty kept = March(foe, from, life, strength);
                bands.Add(kept);
                ChoiceLetter_TributaryThreat left = ThreatLetters(r).FirstOrDefault(k => kept != null && k.bandId == kept.ID);
                if (left == null) problems.Add($"{c}: no letter for the band the colony left them to");
                else
                {
                    SetColonySilver(colony, left.price + 100);
                    stores = Demands.ColonySilver(colony);
                    garrison = life.garrison;
                    Messages.Clear();
                    left.Choices.ToList()[1].action();
                    Expect(c, left.answered && !InStack(left) && !Said("LW_Letter_NoLongerApplies".Translate()) && Demands.ColonySilver(colony) == stores && Math.Abs(life.garrison - garrison) < 0.01f && r.protectedUntilTick == FactionState.Never, "leaving them to it charged or changed something, or said that the letter no longer applied");
                }
                // The letter leaving unanswered: nothing changes either.
                r.lastThreatLetterTick = FactionState.Never;
                WorldParty last = March(foe, from, life, strength);
                bands.Add(last);
                ChoiceLetter_TributaryThreat ignored = ThreatLetters(r).FirstOrDefault(k => last != null && k.bandId == last.ID);
                if (ignored == null) problems.Add($"{c}: no letter for the band whose letter was left to time out");
                else
                {
                    SetColonySilver(colony, ignored.price + 100);
                    stores = Demands.ColonySilver(colony);
                    garrison = life.garrison;
                    Find.LetterStack.RemoveLetter(ignored);
                    Expect(c, ignored.answered && Demands.ColonySilver(colony) == stores && Math.Abs(life.garrison - garrison) < 0.01f && r.protectedUntilTick == FactionState.Never, "a threat letter that left unanswered charged or changed something");
                }
                // No room for a band: the battle is fought at once, no letter, and the town says how it came out.
                stored.maxParties = WorldParty.All.Count;
                r.lastThreatLetterTick = FactionState.Never;
                int open = ThreatLetters(r).Count;
                Battle.TestNoFall = true;
                Messages.Clear();
                BandLaunch instant = Military.LaunchBand(Comp, foe, from, life, strength);
                Expect(c, instant.instant && instant.party == null, "a launch with no room for a band made one");
                Expect(c, ThreatLetters(r).Count == open && r.lastThreatLetterTick == FactionState.Never, "a battle fought at once sent a threat letter");
                Expect(c, Said((instant.result.attackerWon ? "LW_TributaryAttacked_Plundered" : "LW_TributaryAttacked_Repelled").Translate(r.townName, foe.faction.Name)), "the town did not say how the battle came out");
            }
            finally
            {
                Battle.TestNoFall = false;
                stored.maxParties = maxParties;
                foreach (WorldParty p in bands) if (p != null && !p.Destroyed) p.Destroy();
                Tidy(x.record);
                PutBack();
            }
        }

        /// <summary>
        /// Wave Q, t-matters: a held town the colony is paid by is an open matter (when it is due, no amount, nothing made to ask), the convoy on the road replaces the line, and
        /// a suspended rate takes it away.
        /// </summary>
        private static void TributeMatters()
        {
            const string c = "legibility t-matters";
            Case x = Fixture(c);
            if (x == null) return;
            TributaryRecord r = x.record;
            (TributeRate rate, float rateDays, int lastRate) = (r.rate, r.rateDays, r.lastRateTick);
            WorldParty convoy = null;
            try
            {
                int now = Find.TickManager.TicksGame, states = Comp.factionStates.Count;
                string Plain(string t) => t == null ? null : ColoredText.StripTags(t).ToLowerInvariant();
                List<Matter> Mine() => OpenMatters.Build(now).Where(m => m.kind == MatterKind.Tribute && m.target.IsValid && ((m.target.HasWorldObject && m.target.WorldObject == x.town) || (convoy != null && m.target.WorldObject == convoy))).ToList();
                List<Matter> rows = Mine();
                Expect(c, rows.Count == 1, $"{rows.Count} tribute rows for the held town, expected 1");
                if (rows.Count == 1)
                {
                    Matter m = rows[0];
                    Expect(c, m.dueTick == now + Tributaries.DaysToPayment(r) * GenDate.TicksPerDay && m.target.WorldObject == x.town, $"the row is due at {m.dueTick} (expected {now + Tributaries.DaysToPayment(r) * GenDate.TicksPerDay}) and points at {m.target}");
                    Expect(c, Plain(m.what).Contains(Plain(x.town.Label)) && !Plain(m.what).Any(char.IsDigit) && !Plain(m.what).Contains("silver") && !Plain(m.due).Contains("silver"), $"the row reads '{m.what}' / '{m.due}': it names the town and no amount");
                }
                Expect(c, Comp.factionStates.Count == states, $"building the matters made {Comp.factionStates.Count - states} faction states");
                // A convoy on the road, launched as the payment launches one: it is the line, and the click goes to it.
                Map colony = ColonyOf(x);
                convoy = WorldParty.Launch(LWPartyDefOf.LW_Tribute, ClientOf(r), x.town, colony.Parent);
                convoy.silver = 100;
                convoy.strength = 20f;
                convoy.recordId = r.id;
                rows = Mine();
                string road = "LW_Matter_TributeRoad".Translate(x.town.Label.Named("TOWN")).Resolve();
                Expect(c, rows.Count == 1 && rows[0].what == road && rows[0].target.WorldObject == convoy && rows[0].dueTick == now + convoy.TicksToArrive(),
                    $"with a convoy on the road: {rows.Count} rows, '{(rows.Count > 0 ? rows[0].what : "-")}' due {(rows.Count > 0 ? rows[0].dueTick : -1)}; expected '{road}' at {now + convoy.TicksToArrive()} pointing at the convoy");
                convoy.Destroy();
                convoy = null;
                // Nothing is demanded of a suspended town.
                r.rate = TributeRate.Suspended;
                Expect(c, Mine().Count == 0, "a suspended town is still an open matter");
            }
            finally
            {
                r.rate = rate;
                r.rateDays = rateDays;
                r.lastRateTick = lastRate;
                if (convoy != null && !convoy.Destroyed) convoy.Destroy();
                Clean(x);
            }
        }

        /// <summary>
        /// t-goods (g10): the owed row says what was asked of the goods only while a request is pending; a town with no request, and a convoy on the road, read as before.
        /// </summary>
        private static void TributeGoodsMatters()
        {
            const string c = "legibility t-goods";
            Case x = Fixture(c);
            if (x == null) return;
            TributaryRecord r = x.record;
            WorldParty convoy = null;
            try
            {
                GoodsFixture f = GoodsS(c, x);
                if (f == null) return;
                int now = Find.TickManager.TicksGame;
                List<Matter> Mine() => OpenMatters.Build(now).Where(m => m.kind == MatterKind.Tribute && m.target.IsValid && ((m.target.HasWorldObject && m.target.WorldObject == x.town) || (convoy != null && m.target.WorldObject == convoy))).ToList();
                string Plain(string t) => t == null ? null : ColoredText.StripTags(t).ToLowerInvariant();
                int days = Tributaries.DaysToPayment(r);
                string what = "LW_Matter_Tribute".Translate(x.town.Label.Named("TOWN")).Resolve(), paysIn = "LW_Matter_PaysIn".Translate(CountLabel.Days(days)).Resolve();
                List<Matter> rows = Mine();
                Expect(c, rows.Count == 1 && rows[0].what == what && rows[0].due == paysIn, $"automatic: {rows.Count} rows, '{(rows.Count > 0 ? rows[0].what : "-")}' / '{(rows.Count > 0 ? rows[0].due : "-")}', expected '{what}' / '{paysIn}'");
                string asked = Plain("LW_Matter_TributeAsked".Translate(f.med.label).Resolve()), short_ = Plain("LW_Matter_TributeShort".Translate(f.med.label).Resolve()), kept = Plain("LW_Matter_TributeKept".Translate().Resolve());
                Tributaries.AskGoods(r, GoodsAsk.Commodity, f.med);
                rows = Mine();
                Expect(c, rows.Count == 1 && rows[0].what == what && Plain(rows[0].due).Contains(Plain(paysIn)) && Plain(rows[0].due).Contains(asked), $"asked, with a surplus: '{(rows.Count > 0 ? rows[0].due : "-")}' lacks '{asked}'");
                r.goodsRequest = null;
                FreshPeriod(x);
                f = GoodsS(c, x, 0f);
                if (f == null) return;
                Tributaries.AskGoods(r, GoodsAsk.Commodity, f.med);
                rows = Mine();
                Expect(c, rows.Count == 1 && Plain(rows[0].due).Contains(short_), $"asked, none to spare: '{(rows.Count > 0 ? rows[0].due : "-")}' lacks '{short_}'");
                r.goodsRequest = null;
                Tributaries.AskGoods(r, GoodsAsk.Keep, null);
                rows = Mine();
                Expect(c, rows.Count == 1 && Plain(rows[0].due).Contains(kept), $"keep: '{(rows.Count > 0 ? rows[0].due : "-")}' lacks '{kept}'");
                // A convoy on the road: the same row as before, request or not.
                convoy = WorldParty.Launch(LWPartyDefOf.LW_Tribute, ClientOf(r), x.town, ColonyOf(x).Parent);
                convoy.silver = 100;
                convoy.strength = 20f;
                convoy.recordId = r.id;
                rows = Mine();
                string road = "LW_Matter_TributeRoad".Translate(x.town.Label.Named("TOWN")).Resolve();
                Expect(c, rows.Count == 1 && rows[0].what == road && !Plain(rows[0].due).Contains(kept) && !Plain(rows[0].due).Contains(asked) && !Plain(rows[0].due).Contains(short_), $"with a convoy: {rows.Count} rows, '{(rows.Count > 0 ? rows[0].what : "-")}' / '{(rows.Count > 0 ? rows[0].due : "-")}' carries a goods clause");
            }
            finally
            {
                if (convoy != null && !convoy.Destroyed) convoy.Destroy();
                Clean(x);
            }
        }

        /// <summary>
        /// Wave Q, t-overdue (Decision 4): a camp before a held town whose map the colony's people hold, past its deadline, from a faction at peace with the colony: the colony
        /// is told once (it storms the moment they leave), the open matters list it first and urgent, and it storms when the map is gone. Nothing of A5's letter is assumed.
        /// </summary>
        private static void OverdueBeforeHeld()
        {
            const string c = "legibility t-overdue";
            Case x = Fixture(c);
            if (x == null) return;
            LivingWorldSettings stored = LivingWorldMod.Stored;
            LivingWorldTuningDef t = Tuning.T;
            bool sieges = stored.sieges;
            float range = t.siegeAlertRange;
            int maxParties = MakeRoom(2);
            var bands = new List<WorldParty>();
            Faction player = Faction.OfPlayer;
            FactionRelation toColony = null, fromColony = null;
            int toGoodwill = 0, fromGoodwill = 0;
            FactionRelationKind toKind = FactionRelationKind.Neutral, fromKind = FactionRelationKind.Neutral;
            try
            {
                TributaryRecord r = x.record;
                CompSettlementLife life = Life(x);
                Tidy(r);
                stored.sieges = true;
                Sieges.ResetStatics();
                if (!Foe(c, r, x.town, x.old, out FactionState foe, out CompSettlementLife from)) return;
                Faction enemy = foe.faction;
                toColony = enemy.RelationWith(player);
                fromColony = player.RelationWith(enemy);
                (toGoodwill, fromGoodwill, toKind, fromKind) = (toColony.baseGoodwill, fromColony.baseGoodwill, toColony.kind, fromColony.kind);
                foreach (FactionRelation rel in new[] { toColony, fromColony })
                {
                    rel.baseGoodwill = 0;
                    rel.kind = FactionRelationKind.Neutral;
                }
                life.population = 300f; // a town: it has a window
                SetGarrison(life, 50f);
                if (!PartyBudget.CanLaunchNpc())
                {
                    problems.Add($"{c}: no room for a war band though the budget was raised (are the world parties off?)");
                    return;
                }
                WorldParty band = March(foe, from, life, 400f);
                if (band == null)
                {
                    problems.Add($"{c}: no band was launched");
                    return;
                }
                bands.Add(band);
                foreach (ChoiceLetter_TributaryThreat l in ThreatLetters(r).Where(l => l.bandId == band.ID)) Discard(l); // the camp inherited from A3 has none
                band.Tile = x.town.Tile;
                bool gone = band.kind.Worker.ArrivedAtDestination(band);
                Expect(c, !gone && band.Besieging, $"the band did not camp before the held town (gone {gone}, besieging {band.Besieging})");
                if (!band.Besieging) return;
                Expect(c, !enemy.HostileTo(player) && enemy.HostileTo(x.town.Faction), $"{enemy.Name} is hostile to the colony ({enemy.HostileTo(player)}) or not to the town's owner ({enemy.HostileTo(x.town.Faction)}): the case cannot show the held-town reason");
                Expect(c, !Sieges.CampRelevant(x.town, band) && Sieges.Relevant(x.town, band), $"for a band at peace with the colony CampRelevant is {Sieges.CampRelevant(x.town, band)} (expected false) and Relevant {Sieges.Relevant(x.town, band)} (expected true)");
                int now = Find.TickManager.TicksGame;
                Sieges.TestBusyTownId = x.town.ID;
                band.siegeUntilTick = now - 1;
                int notices = Sieges.StatOverdueNotices;
                Sieges.Step(band, now);
                Expect(c, band.Besieging && Sieges.StatOverdueNotices == notices + 1, $"{Sieges.StatOverdueNotices - notices} notices for an overdue camp before a held town (besieging {band.Besieging}), expected 1");
                List<Matter> rows = OpenMatters.Build(now);
                Matter first = rows.FirstOrDefault();
                Expect(c, first != null && first.kind == MatterKind.Siege && first.urgent && first.siege == SiegeState.Overdue && first.target.HasWorldObject && first.target.WorldObject == band,
                    $"the first open matter is '{first?.what}' ({first?.kind}, urgent {first?.urgent}, {first?.siege}), expected the overdue camp, urgent");
                // The people leave: it storms.
                Sieges.TestBusyTownId = -1;
                Battle.TestNoFall = true;
                int battles = HistoryTotals.Battles;
                Sieges.Step(band, now);
                Expect(c, HistoryTotals.Battles == battles + 1 && !band.Besieging, $"after the map was gone the camp fought {HistoryTotals.Battles - battles} battles (expected 1), still besieging {band.Besieging}");
            }
            finally
            {
                Sieges.TestBusyTownId = -1;
                Battle.TestNoFall = false;
                stored.sieges = sieges;
                t.siegeAlertRange = range;
                stored.maxParties = maxParties;
                if (toColony != null)
                {
                    toColony.baseGoodwill = toGoodwill;
                    toColony.kind = toKind;
                    fromColony.baseGoodwill = fromGoodwill;
                    fromColony.kind = fromKind;
                }
                foreach (WorldParty p in bands) if (p != null && !p.Destroyed) p.Destroy();
                Tidy(x.record);
                PutBack();
                Sieges.ResetStatics();
            }
        }

        /// <summary>
        /// A held town's march is A5's (specs/wars.md, t-siege): no march alert, though the town is a friend's within range and the band the colony's enemy, and the threat letter lasts
        /// the siege window on top of the march. A band at peace with the colony is announced nowhere. The band camps before the walls (the held town gets the camp message) and the
        /// letter still holds; its deadline follows the real storm, after a camp attack that held and while the town has a map, and paying for the defenders works during the siege.
        /// With sieges off the letter lasts the march alone, as before.
        /// </summary>
        private static void WarThreatSiege()
        {
            const string c = "wars: threat letter lasts through the siege";
            Case x = Fixture(c);
            if (x == null) return;
            LivingWorldSettings stored = LivingWorldMod.Stored;
            LivingWorldTuningDef t = Tuning.T;
            bool sieges = stored.sieges;
            float range = t.siegeAlertRange;
            int maxParties = MakeRoom(4);
            var bands = new List<WorldParty>();
            Faction player = Faction.OfPlayer, client = ClientOf(x.record);
            // The foe's relation with the colony, both records as they were (set field by field, as TownMapChecks.SetRaidRelation does).
            FactionRelation toColony = null, fromColony = null;
            int toGoodwill = 0, fromGoodwill = 0;
            FactionRelationKind toKind = FactionRelationKind.Neutral, fromKind = FactionRelationKind.Neutral;
            void Colony(FactionRelationKind kind, int goodwill)
            {
                foreach (FactionRelation rel in new[] { toColony, fromColony })
                {
                    rel.baseGoodwill = goodwill;
                    rel.kind = kind;
                }
            }
            Settlement followed = null;
            bool followedWas = false;
            try
            {
                TributaryRecord r = x.record;
                CompSettlementLife life = Life(x);
                Map colony = ColonyOf(x);
                Tidy(r);
                stored.sieges = true;
                t.siegeAlertRange = 1000f;
                Sieges.ResetStatics(); // no alert or camp gap, and no day's count, left by earlier cases
                if (!Foe(c, r, x.town, x.old, out FactionState foe, out CompSettlementLife from)) return;
                Faction enemy = foe.faction;
                toColony = enemy.RelationWith(player);
                fromColony = player.RelationWith(enemy);
                toGoodwill = toColony.baseGoodwill;
                fromGoodwill = fromColony.baseGoodwill;
                toKind = toColony.kind;
                fromKind = fromColony.kind;
                if (!enemy.HostileTo(player)) Colony(FactionRelationKind.Hostile, -80);
                // Every other reason for a march alert holds: only the held-town exclusion keeps it A5's.
                Map home = Neighbourhood.Home;
                Expect(c, enemy.HostileTo(player), $"{enemy.Name} could not be made hostile to the colony");
                Expect(c, !client.HostileTo(player) && client.PlayerGoodwill >= t.siegeAlertMinGoodwill, $"the client is {client.PlayerRelationKind} at goodwill {client.PlayerGoodwill}, below {t.siegeAlertMinGoodwill}: no alert would be held back");
                Expect(c, home != null && home.Tile.Layer == x.town.Tile.Layer && Find.WorldGrid.ApproxDistanceInTiles(home.Tile, x.town.Tile) <= t.siegeAlertRange, "the town is out of the colony's alert range: no alert would be held back");
                if (!PartyBudget.CanLaunchNpc())
                {
                    problems.Add($"{c}: no room for a war band though the budget was raised (are the world parties off?)");
                    return;
                }
                life.population = 300f; // a town: it has a window
                SetGarrison(life, 50f);
                int alerts = Sieges.StatAlerts;
                WorldParty first = March(foe, from, life, 400f);
                if (first == null)
                {
                    problems.Add($"{c}: no band was launched");
                    return;
                }
                bands.Add(first);
                ChoiceLetter_TributaryThreat l = ThreatLetters(r).FirstOrDefault(k => k.bandId == first.ID);
                if (l == null)
                {
                    problems.Add($"{c}: no threat letter for a band marching on the held town");
                    return;
                }
                int minTicks = (int)AccessTools.Field(typeof(Tributaries), "ThreatMinTicks").GetRawConstantValue();
                int window = Sieges.WindowTicks(first, life);
                int expected = Find.TickManager.TicksGame + Mathf.Max(minTicks, first.TicksToArrive()) + window;
                Expect(c, window > 0, $"a town of {life.population:F0} people has no siege window");
                Expect(c, l.TimeoutActive && Math.Abs(l.disappearAtTick - expected) <= 1, $"the letter times out at {l.disappearAtTick}, expected {expected} (the march and a window of {window})");
                Expect(c, Sieges.StatAlerts == alerts && Sieges.AlertReason(x.town, enemy) == null, $"a march on a held town was announced besides A5's letter ({Sieges.StatAlerts - alerts} alerts, reason {Sieges.AlertReason(x.town, enemy)})");
                // A band at peace with the colony: no alert for a followed town, no camp message for the held one.
                followed = Find.WorldObjects.Settlements.Where(s => s != x.town && s.Faction != null && !s.Faction.IsPlayer && s.Faction != enemy && !s.Faction.HostileTo(player) && Tributaries.HeldFor(s) == null)
                    .OrderBy(s => s.ID).FirstOrDefault();
                followedWas = followed != null && Follows.Is(FollowKind.Town, followed.ID);
                if (followed == null || (!followedWas && !Follows.Toggle(FollowKind.Town, followed.ID, followed.Label)))
                {
                    problems.Add($"{c}: no town of a faction at peace with the colony to follow");
                    followed = null;
                }
                else
                {
                    Expect(c, Sieges.AlertReason(followed, enemy) == "LW_SiegeAlert_Followed" && Sieges.CampRelevant(x.town, first), $"the colony's enemy marching on a followed town is not announced ({Sieges.AlertReason(followed, enemy)}), or on the held town has no camp message");
                    Colony(FactionRelationKind.Neutral, 0);
                    string reason = Sieges.AlertReason(followed, enemy);
                    bool camp = Sieges.CampRelevant(x.town, first);
                    Colony(FactionRelationKind.Hostile, -80);
                    Expect(c, reason == null && !camp, $"a band at peace with the colony is announced: alert {reason}, camp message {camp}");
                }
                // It camps: the held town gets the camp message, and the letter still holds and lasts until the storm at least.
                int begun = Sieges.StatBegun, campMessages = Sieges.StatCampMessages;
                first.Tile = x.town.Tile;
                bool gone = first.kind.Worker.ArrivedAtDestination(first);
                Expect(c, !gone && !first.Destroyed && first.Besieging && first.phase == PartyPhase.Outbound && Sieges.StatBegun == begun + 1, $"the band reaching the held town did not camp (besieging {first.Besieging}, phase {first.phase})");
                if (!first.Besieging) return;
                Expect(c, Sieges.StatCampMessages == campMessages + 1, $"{Sieges.StatCampMessages - campMessages} camp messages for the held town");
                var holds = AccessTools.Method(typeof(Tributaries), "ThreatHolds");
                Expect(c, (bool)holds.Invoke(null, new object[] { l, null, null }) && l.disappearAtTick >= first.siegeUntilTick, $"the letter no longer holds for the camped band, or times out at {l.disappearAtTick} before the storm at {first.siegeUntilTick}");
                // A camp attack that held puts the storm off, and the letter's deadline with it (the letter as if close to its end).
                int now = Find.TickManager.TicksGame;
                l.disappearAtTick = now + 50;
                first.siegeUntilTick = now + 100;
                int held = Sieges.StatHeld;
                Sieges.EndRelief(first, new IncidentContext { partyId = first.ID, defendedTownId = x.town.ID, generatedPower = 400f }, 400f, new List<Pawn>(), false);
                int resume = Mathf.Max(now + 100, now + Mathf.RoundToInt(t.siegeResumeHours * GenDate.TicksPerHour));
                Expect(c, first.Besieging && !first.Destroyed && Sieges.StatHeld == held + 1 && first.siegeUntilTick == resume, $"a camp attack that held left the band besieging {first.Besieging} until {first.siegeUntilTick}, expected {resume}");
                Expect(c, l.disappearAtTick == first.siegeUntilTick, $"after a camp attack that held the letter times out at {l.disappearAtTick}, the band storms at {first.siegeUntilTick}");
                // The colony's fight with the camp is open past the letter's deadline and the storm tick: the letter lasts while the fight holds the siege, and is not answered by its timeout.
                l.disappearAtTick = now + 50;
                first.siegeUntilTick = now + 100;
                first.siegeEngagedTick = now;
                var fight = new IncidentContext { id = Comp.NextId(), kind = ContextKind.Raid, partyId = first.ID, defendedTownId = x.town.ID, generatedPower = 400f, lordId = -9, createdTicks = now };
                Comp.contexts.Add(fight);
                int t0 = now + 200;
                try
                {
                    Sieges.Step(first, t0);
                    Expect(c, first.Besieging && first.siegeEngagedTick == now, $"the band stormed or let go of an open fight (besieging {first.Besieging}, engaged {first.siegeEngagedTick})");
                    Expect(c, !l.answered && l.TimeoutActive && l.disappearAtTick > t0, $"while the colony fights the camp the letter times out at {l.disappearAtTick}, before the tick {t0} it was stepped to (answered {l.answered})");
                    held = Sieges.StatHeld;
                    Comp.contexts.Remove(fight);
                    Sieges.EndRelief(first, fight, 400f, new List<Pawn>(), false);
                    Expect(c, first.Besieging && Sieges.StatHeld == held + 1 && !l.answered && l.disappearAtTick >= first.siegeUntilTick, $"after the fight that held the letter times out at {l.disappearAtTick}, the band storms at {first.siegeUntilTick} (answered {l.answered})");
                }
                finally
                {
                    Comp.contexts.Remove(fight);
                    first.siegeEngagedTick = -1;
                }
                // The town has a map: the band waits past its storm tick, and the letter lasts while it waits.
                l.disappearAtTick = now + 50;
                Sieges.TestBusyTownId = x.town.ID;
                int t1 = first.siegeUntilTick + 10;
                Sieges.Step(first, t1);
                Expect(c, first.Besieging && !first.Destroyed && first.phase == PartyPhase.Outbound, $"the band before a town with a map did not wait (besieging {first.Besieging}, phase {first.phase})");
                Expect(c, l.disappearAtTick == t1 + GenDate.TicksPerHour, $"while the band waits the letter times out at {l.disappearAtTick}, expected {t1 + GenDate.TicksPerHour}");
                // Paying for the defenders works during the siege.
                SetColonySilver(colony, l.price + 100);
                string why = Tributaries.CannotPayDefenders(l);
                Expect(c, why == null, "paying for defenders during the siege is refused: " + why);
                int stores = Demands.ColonySilver(colony);
                float garrison = life.garrison;
                Tributaries.PayDefenders(l);
                Expect(c, l.answered && stores - Demands.ColonySilver(colony) == l.price && Math.Abs(life.garrison - (garrison + l.needed)) < 0.01f,
                    $"paying during the siege took {stores - Demands.ColonySilver(colony)} silver of {l.price} and left the garrison at {life.garrison:F1}, expected {garrison + l.needed:F1}");
                Sieges.TestBusyTownId = -1;
                // Sieges off: the letter lasts the march alone, as before.
                stored.sieges = false;
                r.lastThreatLetterTick = FactionState.Never;
                WorldParty second = March(foe, from, life, 400f);
                bands.Add(second);
                ChoiceLetter_TributaryThreat plain = ThreatLetters(r).FirstOrDefault(k => second != null && k.bandId == second.ID);
                if (plain == null) problems.Add($"{c}: no threat letter for a band marching with sieges off");
                else
                {
                    int due = Find.TickManager.TicksGame + Mathf.Max(minTicks, second.TicksToArrive());
                    Expect(c, plain.TimeoutActive && Math.Abs(plain.disappearAtTick - due) <= 1, $"with sieges off the letter times out at {plain.disappearAtTick}, expected {due}");
                }
            }
            finally
            {
                Sieges.TestBusyTownId = -1;
                stored.sieges = sieges;
                t.siegeAlertRange = range;
                stored.maxParties = maxParties;
                if (toColony != null)
                {
                    toColony.baseGoodwill = toGoodwill;
                    toColony.kind = toKind;
                    fromColony.baseGoodwill = fromGoodwill;
                    fromColony.kind = fromKind;
                }
                if (followed != null && !followedWas && Follows.Is(FollowKind.Town, followed.ID)) Follows.Toggle(FollowKind.Town, followed.ID, followed.Label);
                foreach (WorldParty p in bands) if (p != null && !p.Destroyed) p.Destroy();
                Tidy(x.record);
                PutBack();
            }
        }

        /// <summary>
        /// A band the colony hired never threatens its own free town: it is hired against an enemy of the colony, and a free town is never one. The hirer is made one the colony could hire
        /// (hiring on, at peace with the colony, at war with the town's client, with a town of its own), so that the one reason left to refuse the offer is the town's client being no enemy of the colony's.
        /// </summary>
        private static void HireAgainstFreeTown(string c, Case x)
        {
            LivingWorldSettings stored = LivingWorldMod.Stored;
            bool setting = stored.hireWarBands;
            int kept = relationsChanged.Count;
            // The invariant says something only with hiring on and a hirer who could hire; each way it says nothing is a problem and is logged as vacuous.
            void Vacuous(string why) => Log.Message($"{Tag}hired-band invariant VACUOUS in '{c}': {why}");
            try
            {
                stored.hireWarBands = true;
                string off = HiredBands.WhyOff();
                if (off != null)
                {
                    Vacuous($"hiring is off ({off})");
                    problems.Add($"{c}: hiring is off for another reason than its own setting ({off}): the case cannot tell");
                    return;
                }
                Faction player = Faction.OfPlayer, client = ClientOf(x.record);
                Faction hirer = Candidates(x.record, x.old).FirstOrDefault(f => Comp.StateFor(f)?.settlements.Any(t => t.Active && t.Settlement.Faction == f) == true);
                if (hirer == null)
                {
                    Vacuous("no faction the colony could hire against the free town");
                    problems.Add($"{c}: the world has no faction the colony could hire against the free town (the case needs one)");
                    return;
                }
                Relate(player, hirer, FactionRelationKind.Neutral, Math.Max(10, Tuning.T.hireMinGoodwill));
                Relate(client, hirer, FactionRelationKind.Hostile, -80);
                if (hirer.HostileTo(player) || hirer.PlayerGoodwill < Tuning.T.hireMinGoodwill || client.HostileTo(player) || !client.HostileTo(hirer) || !(Neighbourhood.Home?.Parent is Settlement))
                {
                    Vacuous($"{hirer.Name} could not be made a hirer");
                    problems.Add($"{c}: {hirer.Name} could not be made a hirer against the free town (hostile to the colony {hirer.HostileTo(player)}, goodwill {hirer.PlayerGoodwill}, the client hostile to the colony {client.HostileTo(player)}, at war with the hirer {client.HostileTo(hirer)}, colony {Neighbourhood.Home?.Parent is Settlement})");
                    return;
                }
                List<HireOffer> offers = HiredBands.Offers(hirer, x.town);
                string expected = "LW_Hire_EnemyNotHostile".Translate(client.Name).Resolve();
                Expect(c, offers.Count == 1 && offers[0].cannot == expected, $"a free town cannot be hired against for the reason '{(offers.Count == 1 ? offers[0].cannot ?? "none: it can" : "no offer")}', expected '{expected}' (the client is no enemy of the colony's)");
                List<HireOffer> against = HiredBands.OffersAgainst(x.town);
                Expect(c, against.All(h => h.cannot != null), "a band could be hired against the colony's own free town");
                if (against.Count == 0) Vacuous("no hirer was offered against the town, so every offer being refused holds of none");
                else Log.Message($"{Tag}hired-band invariant in '{c}': hiring on (the setting was {(setting ? "on" : "off")}, the case switched it on for its own checks), {against.Count} offers against the free town, all refused: {against.All(h => h.cannot != null)}");
            }
            finally
            {
                stored.hireWarBands = setting;
                PutBackRelations(kept);
            }
        }

        /// <summary>A free town that is taken says nothing of a plunder, and no letter comes of the battle: the Lost letter of the reconcile is the one letter (and stays one).</summary>
        private static void WarTaken()
        {
            const string c = "wars: attacked and taken";
            Case x = HeldTown(c);
            if (x == null) return;
            try
            {
                TributaryRecord r = x.record;
                CompSettlementLife life = Life(x);
                if (!Foe(c, r, x.town, x.old, out FactionState foe, out CompSettlementLife from)) return;
                string lost = "LW_Tributary_LostLabel".Translate(r.townName).Resolve();
                int Lost() => Find.LetterStack.LettersListForReading.Count(k => k.Label.Resolve() == lost);
                int OfWars() => Find.LetterStack.LettersListForReading.Count(k => k is ChoiceLetter_TributaryWar || k is ChoiceLetter_TributaryThreat);
                int lostBefore = Lost(), warsBefore = OfWars();
                // The old masters' army takes it back (reclaimed, theirs as founders); any other faction's conquers it (captured, still the client's origin).
                bool old = Claims.Active && foe.faction == x.old && Claims.ValidClaimant(Comp, x.old, ClientOf(r));
                int OnTown(ChronicleEventDef d) => Comp.chronicle.entries.Count(e => e.def == d && e.worldObjectId == x.town.ID);
                int reclaimedBefore = OnTown(LWChronicleDefOf.LW_SettlementReclaimed), capturedBefore = OnTown(LWChronicleDefOf.LW_SettlementCaptured), capturesBefore = HistoryTotals.Captures;
                int originBefore = life.originalFactionId;
                Battle.TestFall = 2;
                Messages.Clear();
                BattleResult br = AuditFChecks.HostileBattle(foe.faction, from.Settlement, life, 1e6f);
                if (!br.captured)
                {
                    problems.Add($"{c}: the capture that was forced did not capture (the case cannot tell)");
                    return;
                }
                Expect(c, OnTown(LWChronicleDefOf.LW_SettlementReclaimed) == reclaimedBefore + (old ? 1 : 0) && OnTown(LWChronicleDefOf.LW_SettlementCaptured) == capturedBefore + (old ? 0 : 1),
                    $"the capture by {(old ? "the old masters" : "a third party")} chronicled {OnTown(LWChronicleDefOf.LW_SettlementReclaimed) - reclaimedBefore} reclaimed and {OnTown(LWChronicleDefOf.LW_SettlementCaptured) - capturedBefore} captured entries");
                if (!old)
                {
                    Expect(c, life.originalFactionId == originBefore, "a third party's conquest changed the town's origin");
                    Log.Message($"{Tag}wars: attacked and taken: third-party branch (foe {foe.Name})");
                }
                Expect(c, HistoryTotals.Captures == capturesBefore + 1, $"the capture counted {HistoryTotals.Captures - capturesBefore} times");
                Expect(c, !Said("LW_TributaryAttacked_Plundered".Translate(r.townName, foe.faction.Name)) && !Said("LW_TributaryAttacked_Repelled".Translate(r.townName, foe.faction.Name)), "a town that was taken said it was plundered or held out");
                Expect(c, Lost() == lostBefore && OfWars() == warsBefore, $"the battle of a town that fell sent {Lost() - lostBefore} letters of its loss and {OfWars() - warsBefore} of its wars (the reconcile has the one letter)");
                Tributaries.Reconcile(Comp);
                Expect(c, r.state == TributaryState.Lost && Lost() == lostBefore + 1, $"the town is {r.state}, {Lost() - lostBefore} letters for its loss");
                Tributaries.Reconcile(Comp);
                Expect(c, Lost() == lostBefore + 1 && OfWars() == warsBefore, $"{Lost() - lostBefore} letters for its loss after a second reconcile");
            }
            finally
            {
                Battle.TestFall = null;
                Tidy(x.record);
                PutBack();
                Comp.clientFactionsCreated = x.created;
            }
        }

        private const string TakenBackProtectionTag = "lwtest-reclaimed";
        private static int takenBackTownId = -1, takenBackOldId = -1, takenBackEntryId = -1;
        private static bool takenBackQuestTagsWereNull;
        private static float takenBackGarrisonAtSave;

        /// <summary>The old masters' army takes the held town back: reclaimed in the chronicle, theirs as founders (not occupied), no longer anyone's claim, and the A6 ledger reads a recapture, not a rising.</summary>
        private static void WarTakenBack()
        {
            const string c = "wars: taken back by the old masters";
            Case x = HeldTown(c, t => Tributaries.ColonyFor(t).reachable && t.Faction != null && !t.Faction.def.permanentEnemy && FactionState.IsSimulated(t.Faction)
                && SettlementOps.SettlementCount(t.Faction) >= 2 && !Present(t.Faction) && !Tributaries.WasClient(t.Faction));
            if (x == null)
            {
                problems.Add($"{c}: precondition missing: no held town whose old masters can take it back");
                return;
            }
            CompSettlementLife life = Life(x);
            float garrisonBeforeBattle = life.garrison;
            try
            {
                TributaryRecord r = x.record;
                Faction client = ClientOf(r);
                if (!Foe(c, r, x.town, x.old, out FactionState foe, out CompSettlementLife from)) return;
                if (foe.faction != x.old)
                {
                    problems.Add($"{c}: the foe is {foe.Name}, not the old masters {x.old.Name}");
                    return;
                }
                string lost = "LW_Tributary_LostLabel".Translate(r.townName).Resolve();
                int Lost() => Find.LetterStack.LettersListForReading.Count(k => k.Label.Resolve() == lost);
                int OnTown(ChronicleEventDef d) => Comp.chronicle.entries.Count(e => e.def == d && e.worldObjectId == x.town.ID);
                Comp.RebuildIndexes(seedMissing: false);
                Claims.Rebuild(Comp);
                Expect(c, Claims.ClaimantOf(life) == x.old.loadID && !life.Occupied, $"the claim on the held town is {Claims.ClaimantOf(life)} (the old masters are {x.old.loadID}), occupied {life.Occupied}");
                Expect(c, Claims.Count(x.old, client) == 1, $"the old masters' claim count against the client is {Claims.Count(x.old, client)}, expected 1");
                int reclaimedBefore = OnTown(LWChronicleDefOf.LW_SettlementReclaimed), capturedBefore = OnTown(LWChronicleDefOf.LW_SettlementCaptured), capturesBefore = HistoryTotals.Captures;
                int statBefore = Claims.StatReclaimed, lostBefore = Lost();
                Battle.TestFall = 2;
                Messages.Clear();
                BattleResult br = AuditFChecks.HostileBattle(x.old, from.Settlement, life, 1e6f);
                if (!br.captured)
                {
                    problems.Add($"{c}: the capture that was forced did not capture (the case cannot tell)");
                    return;
                }
                Expect(c, OnTown(LWChronicleDefOf.LW_SettlementReclaimed) == reclaimedBefore + 1 && OnTown(LWChronicleDefOf.LW_SettlementCaptured) == capturedBefore,
                    $"the town was chronicled {OnTown(LWChronicleDefOf.LW_SettlementReclaimed) - reclaimedBefore} times as reclaimed and {OnTown(LWChronicleDefOf.LW_SettlementCaptured) - capturedBefore} as captured, expected 1 and 0");
                Expect(c, HistoryTotals.Captures == capturesBefore + 1 && Claims.StatReclaimed == statBefore + 1, $"captures +{HistoryTotals.Captures - capturesBefore}, reclaimed +{Claims.StatReclaimed - statBefore}, expected +1 and +1");
                Expect(c, x.town.Faction == x.old && life.originalFactionId == x.old.loadID && life.occupiedSinceTicks == -1 && !life.Occupied && Claims.ClaimantOf(life) == -1,
                    $"after the battle: owner {x.town.Faction?.Name}, origin {life.originalFactionId} (expected {x.old.loadID}), occupiedSince {life.occupiedSinceTicks}, occupied {life.Occupied}, claimant {Claims.ClaimantOf(life)}");
                Expect(c, !AgencyCampaign.ReturnedByRising(Comp, x.town.ID, x.town.Faction, x.old.loadID, life), "the A6 ledger reads an army's reclaim as a rising");
                Tributaries.Reconcile(Comp);
                Expect(c, r.state == TributaryState.Lost && Lost() == lostBefore + 1, $"the town is {r.state}, {Lost() - lostBefore} letters for its loss");
                Tributaries.Reconcile(Comp);
                Expect(c, Lost() == lostBefore + 1, $"{Lost() - lostBefore} letters for its loss after a second reconcile");
                takenBackTownId = x.town.ID;
                takenBackOldId = x.old.loadID;
                takenBackEntryId = Comp.chronicle.entries.Last(e => e.def == LWChronicleDefOf.LW_SettlementReclaimed && e.worldObjectId == x.town.ID).id;
                // Keep the reclaimed town from rebelling or falling before the save. Remove the tag before serialization.
                takenBackQuestTagsWereNull = x.town.questTags == null;
                (x.town.questTags ??= new List<string>()).Add(TakenBackProtectionTag);
            }
            finally
            {
                Battle.TestFall = null;
                life.garrison = garrisonBeforeBattle;
                Tidy(x.record);
                PutBack();
                Comp.clientFactionsCreated = x.created;
            }
        }

        /// <summary>
        /// A third party's army conquers a held town whose old masters have a claim on it: captured, not reclaimed, and the origin stays the client's (the claim is the old masters' to
        /// press, not the conqueror's). The attacker is, by construction, neither the client nor the old masters.
        /// </summary>
        private static void WarTakenByThirdParty()
        {
            const string c = "wars: taken by a third party";
            Case x = HeldTown(c, t => Tributaries.ColonyFor(t).reachable && t.Faction != null && !t.Faction.def.permanentEnemy && FactionState.IsSimulated(t.Faction)
                && SettlementOps.SettlementCount(t.Faction) >= 2 && !Present(t.Faction) && !Tributaries.WasClient(t.Faction));
            if (x == null)
            {
                problems.Add($"{c}: precondition missing: no held town whose old masters have a claim on it");
                return;
            }
            try
            {
                TributaryRecord r = x.record;
                Faction client = ClientOf(r);
                CompSettlementLife life = Life(x);
                if (!Foe(c, r, x.town, x.old, out FactionState foe, out CompSettlementLife from, not: x.old)) return;
                Faction attacker = foe.faction;
                if (attacker == client || attacker == x.old)
                {
                    problems.Add($"{c}: the attacker {attacker.Name} is the {(attacker == client ? "client" : "old masters")}, not a third party");
                    return;
                }
                string lost = "LW_Tributary_LostLabel".Translate(r.townName).Resolve();
                int Lost() => Find.LetterStack.LettersListForReading.Count(k => k.Label.Resolve() == lost);
                int OnTown(ChronicleEventDef d) => Comp.chronicle.entries.Count(e => e.def == d && e.worldObjectId == x.town.ID);
                Expect(c, Claims.ClaimantOf(life) == x.old.loadID && life.originalFactionId == client.loadID, $"before the battle: claimant {Claims.ClaimantOf(life)} (the old masters are {x.old.loadID}), origin {life.originalFactionId} (the client is {client.loadID})");
                int reclaimedBefore = OnTown(LWChronicleDefOf.LW_SettlementReclaimed), capturedBefore = OnTown(LWChronicleDefOf.LW_SettlementCaptured), capturesBefore = HistoryTotals.Captures;
                int statBefore = Claims.StatReclaimed, lostBefore = Lost(), originBefore = life.originalFactionId;
                Battle.TestFall = 2;
                Messages.Clear();
                BattleResult br = AuditFChecks.HostileBattle(attacker, from.Settlement, life, 1e6f);
                if (!br.captured)
                {
                    problems.Add($"{c}: the capture that was forced did not capture (the case cannot tell)");
                    return;
                }
                Expect(c, x.town.Faction == attacker, $"the town belongs to {x.town.Faction?.Name} after the battle, expected {attacker.Name}");
                Expect(c, OnTown(LWChronicleDefOf.LW_SettlementCaptured) == capturedBefore + 1 && OnTown(LWChronicleDefOf.LW_SettlementReclaimed) == reclaimedBefore,
                    $"the capture by a third party chronicled {OnTown(LWChronicleDefOf.LW_SettlementCaptured) - capturedBefore} captured and {OnTown(LWChronicleDefOf.LW_SettlementReclaimed) - reclaimedBefore} reclaimed entries, expected 1 and 0");
                Expect(c, life.originalFactionId == originBefore, $"a third party's conquest changed the town's origin from {originBefore} to {life.originalFactionId}");
                Expect(c, HistoryTotals.Captures == capturesBefore + 1 && Claims.StatReclaimed == statBefore, $"captures +{HistoryTotals.Captures - capturesBefore}, reclaimed +{Claims.StatReclaimed - statBefore}, expected +1 and +0");
                Tributaries.Reconcile(Comp);
                Expect(c, r.state == TributaryState.Lost && Lost() == lostBefore + 1, $"the town is {r.state}, {Lost() - lostBefore} letters for its loss");
                Tributaries.Reconcile(Comp);
                Expect(c, Lost() == lostBefore + 1, $"{Lost() - lostBefore} letters for its loss after a second reconcile");
                Log.Message($"{Tag}wars: taken by a third party: {attacker.Name} took the town of the client {client.Name} (old masters {x.old.Name})");
            }
            finally
            {
                Battle.TestFall = null;
                Tidy(x.record);
                PutBack();
                Comp.clientFactionsCreated = x.created;
            }
        }

        /// <summary>After the reload: the town taken back is still its old masters', as founders, and the chronicle still says reclaimed (the A6 ledger would still read a recapture).</summary>
        private static void TakenBackAfterReload()
        {
            if (takenBackTownId < 0) return;
            const string c = "wars: taken back by the old masters (after the reload)";
            var s = LivingWorldComponent.WorldObjectById(takenBackTownId) as Settlement;
            Faction old = Comp.FactionById(takenBackOldId);
            CompSettlementLife life = s?.GetComponent<CompSettlementLife>();
            if (s == null || old == null || life == null)
            {
                problems.Add($"{c}: the town (found {s != null}), its old masters (found {old != null}) or its comp (found {life != null}) are gone after the reload");
                return;
            }
            Expect(c, s.Faction == old, $"the owner is {s.Faction?.Name}, not the old masters {old.Name}");
            Expect(c, life.garrison == takenBackGarrisonAtSave, $"the garrison is {life.garrison:G9}, expected {takenBackGarrisonAtSave:G9} from the save");
            Expect(c, s.questTags?.Contains(TakenBackProtectionTag) != true, "the temporary protection tag survived the save");
            Expect(c, life.originalFactionId == takenBackOldId && life.occupiedSinceTicks == -1 && !life.Occupied, $"origin {life.originalFactionId} (expected {takenBackOldId}), occupiedSince {life.occupiedSinceTicks}, occupied {life.Occupied}");
            Expect(c, Claims.ClaimantOf(life) == -1, $"the claim on the town is {Claims.ClaimantOf(life)}");
            ChronicleEntry e = Comp.chronicle.entries.FirstOrDefault(en => en.id == takenBackEntryId);
            Expect(c, e != null && e.def == LWChronicleDefOf.LW_SettlementReclaimed && e.worldObjectId == takenBackTownId, "the reclaimed entry is not in the chronicle after the reload");
            Expect(c, !AgencyCampaign.ReturnedByRising(Comp, takenBackTownId, s.Faction, takenBackOldId, life), "after the reload the A6 ledger reads the army's reclaim as a rising");
            Log.Message($"{Tag}{c}: checked");
        }

        /// <summary>
        /// The hooks do nothing before the landing (history), with the setting off, and for a town that is not held: no letter, no message, nothing recorded; with them on,
        /// the same calls do speak (the case is no empty check).
        /// </summary>
        private static void WarNoOps()
        {
            const string c = "wars: hooks are no-ops";
            Case x = Fixture(c);
            if (x == null) return;
            Faction third = Neutral(c, x.record, x.old);
            if (third == null) return;
            Faction player = Faction.OfPlayer;
            LivingWorldSettings stored = LivingWorldMod.Stored;
            bool setting = stored.tributaries;
            int maxParties = MakeRoom(2);
            WorldParty band = null;
            Faction client = ClientOf(x.record);
            try
            {
                TributaryRecord r = x.record;
                CompSettlementLife life = Life(x);
                Tidy(r);
                int wars = WarLetters(r).Count, threats = ThreatLetters(r).Count;
                bool Quiet(string what)
                {
                    bool quiet = WarLetters(r).Count == wars && ThreatLetters(r).Count == threats && r.lastThreatLetterTick == FactionState.Never && r.protectedUntilTick == FactionState.Never && r.abandonedUntilTick == FactionState.Never && r.toldWars.Count == 0;
                    Expect(c, quiet, what + ": a letter was sent or something was recorded");
                    return quiet;
                }
                // A war of the free town with a neutral faction and with an enemy of the colony's: the first would be a letter, the second a message.
                void Wars(string what)
                {
                    Messages.Clear();
                    War neutral = StartTestWar(third, client);
                    Quiet(what + " (a neutral enemy)");
                    Diplomacy.EndWar(neutral, null);
                    Relate(player, third, FactionRelationKind.Hostile, -80);
                    War hostile = StartTestWar(third, client);
                    Quiet(what + " (an enemy of the colony's)");
                    Expect(c, !Said("LW_TributaryWar_Enemy".Translate(r.townName, third.Name)), what + ": a message for a war with an enemy of the colony's");
                    Diplomacy.EndWar(hostile, null);
                    Relate(player, third, FactionRelationKind.Neutral, -70);
                }
                stored.tributaries = false;
                Wars("the setting off");
                stored.tributaries = setting;
                using (SimClock.History(-GenDate.TicksPerYear)) Wars("history");
                // A band to march with, and a town of the foe's that is not held.
                if (Foe(c, r, x.town, x.old, out FactionState foe, out CompSettlementLife from))
                {
                    if (!PartyBudget.CanLaunchNpc()) problems.Add($"{c}: no room for a war band though the budget was raised (are the world parties off?)");
                    else
                    {
                        stored.tributaries = false;
                        band = March(foe, from, life, 400f);
                        Quiet("a band with the setting off");
                        stored.tributaries = setting;
                        if (band == null) problems.Add($"{c}: no band was launched");
                        else
                        {
                            // History: the clock runs in the past.
                            using (SimClock.History(-GenDate.TicksPerYear))
                            {
                                Tributaries.Notify_Marching(band, life);
                                Quiet("a band in history");
                            }
                            // A town that is not held.
                            CompSettlementLife free = Comp.activeSettlements.FirstOrDefault(t => t.Settlement.Faction != client && t.Settlement.Faction != from.Settlement.Faction && Tributaries.HeldFor(t.Settlement) == null);
                            int all = Find.LetterStack.LettersListForReading.Count(k => k is ChoiceLetter_TributaryThreat);
                            if (free != null)
                            {
                                Tributaries.Notify_Marching(band, free);
                                Expect(c, Find.LetterStack.LettersListForReading.Count(k => k is ChoiceLetter_TributaryThreat) == all, "a band marching on a town that is not held sent a letter");
                            }
                            // The outcome of a battle: nothing with the setting off or in history, and (the control) a message with both on.
                            var won = new BattleResult { attackerWon = true };
                            Faction attacker = foe.faction;
                            string plundered = "LW_TributaryAttacked_Plundered".Translate(r.townName, attacker.Name).Resolve();
                            Messages.Clear();
                            stored.tributaries = false;
                            Tributaries.Notify_Attacked(life, attacker, won);
                            stored.tributaries = setting;
                            using (SimClock.History(-GenDate.TicksPerYear)) Tributaries.Notify_Attacked(life, attacker, won);
                            Expect(c, !Said(plundered), "a battle with the setting off or in history was reported");
                            Tributaries.Notify_Attacked(life, attacker, won);
                            Expect(c, Said(plundered), "a battle of a free town was not reported with the hooks on (the case cannot tell)");
                        }
                    }
                }
                // A war between two factions that are nobody's clients.
                Faction a = Find.FactionManager.AllFactionsListForReading.FirstOrDefault(f => FactionState.IsSimulated(f) && f != client && f != x.old && !Tributaries.WasClient(f) && f != third);
                if (a != null)
                {
                    War w = StartTestWar(a, third);
                    Quiet("a war that is no free town's");
                    Diplomacy.EndWar(w, null);
                }
            }
            finally
            {
                stored.tributaries = setting;
                stored.maxParties = maxParties;
                if (band != null && !band.Destroyed) band.Destroy();
                Tidy(x.record);
                PutBack();
            }
        }

        // -- Across the save and the removal --

        private static int boundaryWarId = -1, boundaryAnsweredWarId = -1, boundaryEnemyId = -1, boundaryBandId = -1, boundaryPrice, boundaryWarEnds, boundaryThreatEnds;
        private static float boundaryNeeded;
        private static bool boundaryLettersChecked;

        /// <summary>Just before the save: both letters open on the held town, to be answered after the load, and a letter answered already (it stays so).</summary>
        private static void PrepareBoundaryLetters(TributaryRecord r, Settlement s)
        {
            const string c = "wars: across the save";
            boundaryWarId = boundaryAnsweredWarId = boundaryBandId = -1;
            boundaryLettersChecked = false;
            OpenLetters o = OpenBoth(c, r, s, Comp.FactionById(r.oldFactionId));
            if (o == null) return;
            // The hook called again for the same war, before the save: one letter.
            Tributaries.Notify_WarStarted(Comp, o.warRecord);
            Expect(c, WarLetters(r).Count(l => l.warId == o.warRecord.id) == 1 && Told(o.warRecord.id) == 1, $"{Told(o.warRecord.id)} letters for one war after the hook was called twice, before the save");
            // A letter answered before the save, in the archive only: it must come back answered.
            Faction enemy = Comp.FactionById(o.war.enemyFactionId);
            ChoiceLetter_TributaryWar done = OpenWar(c, r, enemy, out War doneWar);
            if (done == null) return;
            done.Choices.ToList()[1].action();
            r.abandonedUntilTick = FactionState.Never;
            Expect(c, done.answered && !InStack(done), "the letter answered before the save is still open");
            boundaryWarId = o.warRecord.id;
            boundaryAnsweredWarId = doneWar.id;
            boundaryEnemyId = o.war.enemyFactionId;
            boundaryBandId = o.band.ID;
            boundaryNeeded = o.threat.needed;
            boundaryPrice = o.threat.price;
            boundaryWarEnds = o.war.disappearAtTick;
            boundaryThreatEnds = o.threat.disappearAtTick;
        }

        /// <summary>After the load: the letters have their ids, re-resolve and can be answered; the band is still on its way; the war is still told once.</summary>
        private static void CheckBoundaryLetters(LivingWorldComponent comp, TributaryRecord r)
        {
            const string c = "wars: across the save";
            if (boundaryWarId < 0) return; // the run reports it: boundaryLettersChecked stays false
            ChoiceLetter_TributaryWar war = WarLetters(r).FirstOrDefault(l => l.warId == boundaryWarId);
            ChoiceLetter_TributaryThreat threat = ThreatLetters(r).FirstOrDefault(l => l.bandId == boundaryBandId);
            War warRecord = comp.wars.Find(w => w.id == boundaryWarId);
            if (war == null || threat == null || warRecord == null)
            {
                problems.Add($"{c}: a letter or the war is gone after the load (war letter {war != null}, threat letter {threat != null}, war {warRecord != null})");
                boundaryLettersChecked = true;
                return;
            }
            Expect(c, war.enemyFactionId == boundaryEnemyId && !war.answered && war.TimeoutActive && war.disappearAtTick == boundaryWarEnds, "the war letter came back changed");
            Expect(c, Math.Abs(threat.needed - boundaryNeeded) < 0.01f && threat.price == boundaryPrice && !threat.answered && threat.TimeoutActive && threat.disappearAtTick == boundaryThreatEnds, "the threat letter came back changed");
            ChoiceLetter_TributaryWar done = Find.Archive.ArchivablesListForReading.OfType<ChoiceLetter_TributaryWar>().FirstOrDefault(l => l.warId == boundaryAnsweredWarId);
            Expect(c, done != null && done.answered && done.Choices.Count() == 1, "the letter answered before the save came back open");
            // The war is told once across the load: the hook called again sends no second letter.
            Tributaries.Notify_WarStarted(comp, warRecord);
            Expect(c, WarLetters(r).Count(l => l.warId == boundaryWarId) == 1 && Told(boundaryWarId) == 1, $"{Told(boundaryWarId)} letters for one war after the hook was called again after the load");
            string cannot = Tributaries.CannotPayDefenders(threat);
            Expect(c, cannot == null || cannot == "LW_TributaryThreat_NoSilver".Translate(threat.price).Resolve(), $"the band is not on its way to the town after the load, or the letter does not know it: '{cannot}'");
            List<DiaOption> options = war.Choices.ToList();
            Expect(c, options.Count == 3 && !options[1].disabled, "the war letter does not offer its answers after the load");
            options[1].action();
            Expect(c, Math.Abs(r.abandonedUntilTick - (SimClock.Now + 60 * GenDate.TicksPerDay)) <= 1 && war.answered, "the war letter could not be answered after the load");
            // And when its letter has left, still once.
            Tributaries.Notify_WarStarted(comp, warRecord);
            Expect(c, WarLetters(r).All(l => l.warId != boundaryWarId) && Told(boundaryWarId) == 1, "the hook called again after the letter was answered sent another");
            Discard(threat);
            WorldParty band = WorldParty.All.FirstOrDefault(p => p.ID == boundaryBandId);
            if (band != null) band.Destroy();
            Tidy(r); // the wars of the boundary (their ids outlived the load), the letters left, the terms set
            PutBack();
            boundaryLettersChecked = true;
        }

        private static readonly Dictionary<Letter, bool> answeredAtRemoval = new Dictionary<Letter, bool>();

        private static void WarLetterLeaves(ChoiceLetter_TributaryWar __instance) => answeredAtRemoval[__instance] = __instance.answered;

        private static void ThreatLetterLeaves(ChoiceLetter_TributaryThreat __instance) => answeredAtRemoval[__instance] = __instance.answered;

        /// <summary>Patches the two letters' <c>Removed</c> to note whether each was answered when it left the stack. Null (and a problem in <paramref name="bad"/>): it could not be done.</summary>
        private static Harmony WatchRemoval(string c, List<string> bad)
        {
            answeredAtRemoval.Clear();
            var harmony = new Harmony("urekd.livingworld.test.removal-order");
            try
            {
                harmony.Patch(AccessTools.Method(typeof(ChoiceLetter_TributaryWar), nameof(Letter.Removed)), prefix: new HarmonyMethod(typeof(TributaryChecks), nameof(WarLetterLeaves)));
                harmony.Patch(AccessTools.Method(typeof(ChoiceLetter_TributaryThreat), nameof(Letter.Removed)), prefix: new HarmonyMethod(typeof(TributaryChecks), nameof(ThreatLetterLeaves)));
                return harmony;
            }
            catch (Exception e)
            {
                harmony.UnpatchAll(harmony.Id);
                bad.Add($"{c}: the letters could not be watched when they leave the stack: {e.GetType().Name}: {e.Message}");
                return null;
            }
        }

        /// <summary>The preparation answers every open letter of the wars without firing its default, and takes it from the stack and the archive. Problems, by name (a fixture that could not be made is one).</summary>
        private static IEnumerable<string> PrepareWithLetters(string c, TributaryRecord held, Settlement town, Action prepare)
        {
            var bad = new List<string>();
            int before = problems.Count;
            OpenLetters o = OpenBoth(c, held, town, Comp.FactionById(held.oldFactionId));
            PutBack();
            if (o == null)
            {
                // The fixture failed: that is the run's problem, not a skip (the preparation still happens, so that what follows has its save).
                bad.AddRange(problems.Skip(before));
                problems.RemoveRange(before, problems.Count - before);
                bad.Add($"{c}: no letters were open for the preparation to answer");
                prepare();
                return bad;
            }
            int aside = Chronicle(LWChronicleDefOf.LW_TributaryAbandoned);
            // What the letters said when they left the stack: a threat letter's own default is to be answered, so only the moment it leaves tells whether the preparation answered it first.
            Harmony watch = WatchRemoval(c, bad);
            try
            {
                prepare();
            }
            finally
            {
                if (watch != null) watch.UnpatchAll(watch.Id);
            }
            if (InStack(o.war) || InStack(o.threat)) bad.Add($"{c}: an open letter of a free town's war is still in the stack after the preparation");
            if (!o.war.answered || !o.threat.answered) bad.Add($"{c}: an open letter was not answered by the preparation");
            if (watch != null)
            {
                if (!answeredAtRemoval.TryGetValue(o.war, out bool war) || !war) bad.Add($"{c}: the war letter was not marked answered before it left the stack (it left {(answeredAtRemoval.ContainsKey(o.war) ? "unanswered" : "without being removed")}: its default would fire)");
                if (!answeredAtRemoval.TryGetValue(o.threat, out bool threat) || !threat) bad.Add($"{c}: the threat letter was not marked answered before it left the stack (it left {(answeredAtRemoval.ContainsKey(o.threat) ? "unanswered" : "without being removed")})");
            }
            if (held.abandonedUntilTick != FactionState.Never || held.protectedUntilTick != FactionState.Never || Chronicle(LWChronicleDefOf.LW_TributaryAbandoned) != aside) bad.Add($"{c}: a letter fired its default when the save was prepared");
            if (Find.Archive.ArchivablesListForReading.Any(a => a is ChoiceLetter_TributaryWar || a is ChoiceLetter_TributaryThreat)) bad.Add($"{c}: a letter of a free town's war is still in the archive");
            return bad;
        }

        // ---- Plan agencyremoval: the saves for tools/removal-check.sh ---------------------------------------------

        /// <summary>
        /// At the end of the run, the saves the removal check loads in a game without the mod: with nothing held (the baseline of load errors) and with a
        /// town held through the real path, each prepared for removal and, as the "isolated fixture", not prepared (only the world parties gone, which
        /// are expected not to load without the mod). A held town's save has a sidecar file naming the town and its client.
        /// </summary>
        private static IEnumerable<string> RemovalSaves()
        {
            var bad = new List<string>();
            try
            {
                LivingWorldComponent comp = Comp;
                comp.RebuildIndexes(seedMissing: true);
                foreach (WorldParty p in WorldParty.All.ToArray()) p.Destroy();
                // v0.4 G2 (§11): the control pair carries no followup fixtures, naturally accumulated history included.
                FollowupChecks.ClearFollowupData(comp);
                GameDataSaveLoader.SaveGame("LW-baseline-raw");
                LivingWorldMod.PrepareForRemoval();
                GameDataSaveLoader.SaveGame("LW-baseline");
                comp.preparedForRemoval = false;
                bad.AddRange(RemovalThoughts());
                comp.preparedForRemoval = false;
                Settlement s = PickTown(t => Tributaries.ClientDefFor(t.Faction.def) != null && !t.Faction.def.permanentEnemy);
                if (s == null)
                {
                    bad.Add("removal: no town to hold");
                    return bad;
                }
                Assault a = Attack(s);
                Defeat("removal", s, HoldChoice.Hold);
                TributaryRecord r = Tributaries.RecordFor(s.ID);
                if (r == null)
                {
                    bad.Add("removal: the town did not yield");
                    return bad;
                }
                Leave(a);
                Pump(r);
                if (r.state != TributaryState.Held)
                {
                    bad.Add($"removal: the town is {r.state}, not held");
                    return bad;
                }
                string info = $"settlement={s.ID}\nfaction={r.clientFactionId}\n";
                info += XenoChecks.RemovalPawn(bad); // a retained pawn of a xenotype outside its faction's set, made through a town's scope (D4)
                foreach (WorldParty p in WorldParty.All.ToArray()) p.Destroy(); // none of the world's parties are in the unprepared fixture
                // v0.4 G2 (§11): the followup fixtures ride this pair only, staged immediately before the raw save;
                // the preparation below must clear all four details before the prepared save is written.
                FollowupChecks.SeedRemoval(comp);
                GameDataSaveLoader.SaveGame("LW-removal-raw");
                File.WriteAllText(Path.Combine(GenFilePaths.SavedGamesFolderPath, "LW-removal-raw.info"), info);
                // A tribute convoy on the road when the save is prepared: the preparation refuses while it is in transit (it has no verifiable receipt here),
                // the convoy is delivered by its own worker once it arrives, and only then does the preparation go through and the save get written.
                Tributaries.TestRevolt = false;
                for (int day = 0; day < Tuning.T.tributeIntervalDays; day++) Tributaries.DailyStep(comp, 1f, r);
                Tributaries.TestRevolt = null;
                WorldParty onRoad = Convoy(r);
                if (onRoad == null && r.payments == 0) bad.Add($"removal: no tribute on the road after {Tuning.T.tributeIntervalDays} days (accrued {r.accruedSilver:F1}, parties {WorldParty.All.Count})");
                if (onRoad != null)
                {
                    LivingWorldMod.PrepareForRemoval();
                    if (comp.preparedForRemoval) bad.Add("removal: the preparation prepared a save with a paid tribute convoy still on the road");
                    if (Convoy(r) != onRoad || onRoad.Destroyed || r.payments != 0) bad.Add($"removal: the refusal did not leave the convoy intact ({r.payments} payments, destroyed {onRoad.Destroyed})");
                    Arrive(onRoad);
                    if (r.payments != 1 || Convoy(r) != null) bad.Add($"removal: the convoy did not deliver on arrival ({r.payments} payments, {WorldParty.All.Count(p => p.kind == LWPartyDefOf.LW_Tribute && p.recordId == r.id)} convoys left)");
                }
                var purchases = PurchaseOrderChecks.RemovalFixture(bad); // a merchant's open order, its letters and a delivered stack (specs/orders.md, R)
                var invitation = BridgeChecks.InviteRemovalFixture(bad, s.Faction, out string inviteInfo);
                // The arrivals cleanup removes map things and lords created after its snapshot. Take it after the saved invitation visit.
                var arrivals = BridgeChecks.ArrivalRemovalFixture(bad); // a merchant party held at the colony's door, its letter in the stack and the archive (specs/arrivals.md, R)
                bad.AddRange(PrepareWithLetters("removal", r, s, LivingWorldMod.PrepareForRemoval)); // both letters of a free town's war open
                bad.AddRange(purchases());
                bad.AddRange(arrivals());
                bad.AddRange(invitation());
                if (r.payments != 1 || WorldParty.All.Any(p => p.kind == LWPartyDefOf.LW_Tribute)) bad.Add($"removal: the tribute on the road was not delivered by the preparation ({r.payments} payments, {WorldParty.All.Count(p => p.kind == LWPartyDefOf.LW_Tribute)} convoys left)");
                if (!comp.preparedForRemoval) bad.Add("removal: the save was taken without the preparation setting its flag");
                GameDataSaveLoader.SaveGame("LW-removal");
                File.WriteAllText(Path.Combine(GenFilePaths.SavedGamesFolderPath, "LW-removal.info"), info + inviteInfo);
                Log.Message($"{Tag}removal saves made: {s.Label} is the free town of {ClientOf(r)?.Name} (tribute on the road: {onRoad != null}, payments {r.payments})");
            }
            catch (Exception e)
            {
                bad.Add($"removal: {e.GetType().Name}: {e.Message}");
            }
            return bad;
        }

        /// <summary>
        /// The mod's own memories (every ThoughtDef of its pack) on a colonist, a second spawned pawn and a world pawn, an entry of the play log for each of its interactions, the last interaction of the two spawned pawns (a world pawn has
        /// no interaction tracker) and an event of the mod in the history: saved as "LW-thoughts-raw", then, after the preparation, none is left
        /// on any pawn that can be saved or in the play log, the mod's world talk has no weight for a pair of colonists any more (vanilla picks it at random for as long as the save is played) and the save "LW-thoughts" has none
        /// (tools/removal-check.sh: it loads both without the mod, and only the first logs LW_ defs it could not load).
        /// </summary>
        private static IEnumerable<string> RemovalThoughts()
        {
            var bad = new List<string>();
            ModContentPack pack = LoadedModManager.GetMod<LivingWorldMod>().Content;
            List<ThoughtDef> own = DefDatabase<ThoughtDef>.AllDefsListForReading.Where(d => d.modContentPack == pack && d.IsMemory).ToList();
            if (own.Count == 0) bad.Add("removal thoughts: the mod has no memory defs (fixture)");
            List<Pawn> colonists = PawnsFinder.AllMaps_FreeColonists.Where(p => p.needs?.mood?.thoughts?.memories != null && p.interactions != null).ToList();
            Pawn world = Find.WorldPawns.AllPawnsAlive.FirstOrDefault(p => p.RaceProps.Humanlike && p.needs?.mood?.thoughts?.memories != null);
            if (colonists.Count < 2 || world == null)
            {
                bad.Add($"removal thoughts: no pawns to give memories to (colonists {colonists.Count}, world pawn {world != null}; fixture)");
                return bad;
            }
            Pawn colonist = colonists[0], mate = colonists[1];
            foreach (Pawn p in new[] { colonist, mate, world })
                foreach (ThoughtDef d in own)
                    p.needs.mood.thoughts.memories.TryGainMemory(d, colonist == p ? world : colonist);
            int given = own.Sum(d => PawnsFinder.AllMapsWorldAndTemporary_AliveOrDead.Sum(p => p.needs?.mood?.thoughts?.memories?.Memories.Count(m => m.def == d) ?? 0));
            if (colonist.needs.mood.thoughts.memories.GetFirstMemoryOfDef(LWThoughtDefOf.LW_HomeRazed) == null) bad.Add("removal thoughts: the colonist did not take LW_HomeRazed (fixture)");
            if (world.needs.mood.thoughts.memories.GetFirstMemoryOfDef(LWThoughtDefOf.LW_HomeRazed) == null) bad.Add("removal thoughts: the world pawn did not take LW_HomeRazed (fixture)");
            List<InteractionDef> ownTalk = DefDatabase<InteractionDef>.AllDefsListForReading.Where(d => d.modContentPack == pack).ToList();
            if (ownTalk.Count == 0) bad.Add("removal thoughts: the mod has no interaction defs (fixture)");
            foreach (InteractionDef d in ownTalk) Find.PlayLog.Add(new PlayLogEntry_Interaction(d, colonist, mate, null));
            foreach (Pawn p in new[] { colonist, mate })
            {
                Traverse.Create(p.interactions).Field("lastInteractionDef").SetValue(ownTalk[0]);
                if (Traverse.Create(p.interactions).Field("lastInteractionDef").GetValue<InteractionDef>() != ownTalk[0]) bad.Add($"removal thoughts: lastInteractionDef was not set on {p.LabelShort} (fixture)");
            }
            // The mod's history events are positional in a save (DefMap), so no load error is expected from one; recorded so that the check shows it.
            Faction other = Find.FactionManager.AllFactionsVisible.FirstOrDefault(f => !f.IsPlayer && !f.defeated && f.HasGoodwill && !f.def.permanentEnemy);
            if (other == null) bad.Add("removal thoughts: no faction to record a history event with (fixture)");
            else other.TryAffectGoodwillWith(Faction.OfPlayer, 1, false, false, LWHistoryDefOf.LW_SentAid);
            // The world talk the vanilla social tick picks at random: some of it has weight before, none after (it does not look at the setting, so it checks the preparation itself).
            Dictionary<InteractionDef, float> weights = ownTalk.ToDictionary(d => d, d => d.Worker.RandomSelectionWeight(colonist, mate));
            if (!weights.Values.Any(w => w > 0f)) bad.Add("removal thoughts: no interaction of the mod has a weight before the preparation (fixture)");
            GameDataSaveLoader.SaveGame("LW-thoughts-raw");
            LivingWorldMod.PrepareForRemoval();
            int weightedAfter = 0;
            foreach (InteractionDef d in ownTalk)
            {
                float w = d.Worker.RandomSelectionWeight(colonist, mate);
                if (w != 0f) weightedAfter++;
                if (w != 0f) bad.Add($"removal thoughts: {d.defName} still has the weight {w} for two colonists after the preparation (it was {weights[d]}), so it would be picked again and logged in a save");
            }
            int talkLeft = Find.PlayLog.AllEntries.Count(e => e is PlayLogEntry_Interaction && Traverse.Create(e).Field("intDef").GetValue<InteractionDef>()?.modContentPack == pack)
                + PawnsFinder.AllMapsWorldAndTemporary_AliveOrDead.Count(p => p.interactions != null && Traverse.Create(p.interactions).Field("lastInteractionDef").GetValue<InteractionDef>()?.modContentPack == pack);
            int left = PawnsFinder.AllMapsWorldAndTemporary_AliveOrDead.Sum(p => p.needs?.mood?.thoughts?.memories?.Memories.Count(m => m.def?.modContentPack == pack) ?? 0);
            if (left != 0) bad.Add($"removal thoughts: {left} memories of the mod are left after the preparation (of {given} given)");
            if (talkLeft != 0) bad.Add($"removal thoughts: {talkLeft} play log entries and last interactions of the mod are left after the preparation");
            bad.AddRange(RemovalGates(colonist));
            GameDataSaveLoader.SaveGame("LW-thoughts");
            Log.Message($"{Tag}removal thoughts: {given} memories of {own.Count} defs given, {left} left after the preparation; {ownTalk.Count} interactions of the mod in the play log and on two pawns, {talkLeft} entries and pawns left; "
                + $"{weights.Count(w => w.Value > 0f)} of them had a weight before, {weightedAfter} after");
            return bad;
        }

        /// <summary>After the preparation, news from home (the one vanilla-driven path that gives a colonist a memory of the mod: the colony razes or takes a town) gives none.</summary>
        private static IEnumerable<string> RemovalGates(Pawn colonist)
        {
            var bad = new List<string>();
            LivingWorldComponent comp = Comp;
            Settlement town = Find.WorldObjects.Settlements.FirstOrDefault();
            if (town == null) return bad;
            var root = new PawnRoot { pawn = colonist, settlementId = town.ID, settlementName = town.Label, factionId = town.Faction?.loadID ?? -1 };
            comp.roots.Add(root);
            try
            {
                Roots.Notify(town, HomeNews.Helped);
                if (colonist.needs.mood.thoughts.memories.GetFirstMemoryOfDef(LWThoughtDefOf.LW_HomeHelped) != null) bad.Add("removal thoughts: news from home gave the colonist a memory of the mod after the preparation");
            }
            finally
            {
                comp.roots.Remove(root);
                colonist.needs.mood.thoughts.memories.RemoveMemoriesOfDef(LWThoughtDefOf.LW_HomeHelped);
            }
            return bad;
        }

        // ---- The end ---------------------------------------------------------------------------------------------

        /// <summary>Cases that must run to the end (not skip): a sparse world cannot pass with the destructive ones skipped. Ideology cases depend on the DLC and are left out.</summary>
        private static readonly string[] CoreCases =
        {
            "quest waits across the save", "quest wait ends", "two maps", "failure: client stage once", "failure: after the client was made", "failure: capture stage once",
            "failure: deed stage once", "failure: war stage once", "failure: commit stage once", "failure: aborts before ownership", "failure: aborts before the client",
            "failure: rolls forward from the deed", "failure: rolls forward from the war", "failure: rolls forward from the commit",
            "no empty client: made, then the town changed hands", "no empty client: capture failed, then the town changed hands", "no empty client: deed failed, then the town changed hands",
            "prepare for removal with transfers under way", "retry waits for a quest", "cap below zero", "resubmission", "release", "client rules", "tribute from a neutral client",
            "tribute: accrual", "tribute: goods", "tribute: delivery", "loyalty: terms", "wars: stand with", "wars: stand aside", "wars: answers count once", "wars: quest-locked enemy", "wars: stale client", "wars: threat letter", "wars: attacked and taken", "wars: hooks are no-ops",
        };

        private static IEnumerable<string> Final()
        {
            if (!queued) problems.Add("no case ever started");
            if (queue.Count > 0) problems.Add($"{queue.Count} cases did not run");
            if (later.Count > 0) problems.Add($"{later.Count} later checks did not run");
            foreach (string name in CoreCases)
                if (!completed.Contains(name)) problems.Add($"the core case '{name}' did not run to the end (skipped, or not run): the world gave too few towns");
            if (!completed.Any(n => n.StartsWith("real path: ", StringComparison.Ordinal))) problems.Add("no real path case ran to the end");
            if (!roundTripChecked) problems.Add("the round trip through the save was not checked");
            if (!boundaryLettersChecked) problems.Add("the letters of a free town's war were not checked across the save (their fixture could not be made, or the held town was gone before the save)");
            Log.Message($"{Tag}{ran} cases, {skipped} skipped, {problems.Count} problems; {TributaryMetrics()}");
            Log.Message($"{Tag}hostility cache check: {hostilityJudged} faction/map pairs judged, {hostilitySkipped} skipped (no pawn of the faction spawned on the map)"
                + (hostilityJudged == 0 ? "; VACUOUS: no fixture faction had a pawn on any map, so only the colony's agreement with each faction was checked" : ""));
            if (problems.Count == 0)
                try
                {
                    PrepareAndReEnable();
                }
                catch (Exception e)
                {
                    problems.Add($"prepare for removal: {e.GetType().Name}: {e.Message}");
                }
            return problems;
        }

        /// <summary>
        /// Preparing the save for removal drops what had yielded and switches the subsystem off; re-enabling reconciles first. Last, because it
        /// takes every world party and the sim's setting with it.
        /// </summary>
        private static void PrepareAndReEnable()
        {
            const string c = "prepare for removal";
            LivingWorldComponent comp = Comp;
            // The held town is one that can reach the colony: a convoy walks only there (what the world did to the others by now is not this case's to depend on).
            // It is picked first (PickTown goes by distance, so the nearest unused town is the likeliest to be reachable); the town that yields can be any other.
            Settlement t = PickTown(town => Tributaries.ColonyFor(town).reachable);
            Settlement s = t == null ? null : PickTown();
            if (s == null || t == null)
            {
                problems.Add($"{c}: precondition missing: no {(t == null ? "town that can reach the colony" : "second town (for the one that yields)")} left for the case");
                return;
            }
            TributaryRecord yielded = Yielded(s), held = Yielded(t);
            Pump(held);
            Faction client = ClientOf(held);
            if (held.state != TributaryState.Held || client == null)
            {
                problems.Add($"{c}: precondition missing: no held town to prepare ({held.state})");
                return;
            }
            // Tribute on the road is delivered by the preparation, not lost with the parties. What a payment needs is given here, not found: the town as the
            // other tribute cases have it (300 people, a rich client, nothing in the stores) pays in silver whatever raids, famine and wars it went through,
            // and the party budget has the room for its convoy.
            Fund(new Case { name = c, town = t, old = Comp.FactionById(held.oldFactionId), record = held });
            // The payment carries goods as well as silver: a surplus of food, as the other tribute cases give it.
            CompSettlementLife life = t.GetComponent<CompSettlementLife>();
            life.stock[LWDefOf.LW_Food.index] = 1.2f * life.TargetStock(LWDefOf.LW_Food) + 400f;
            int maxParties = MakeRoom(1);
            int budget = LivingWorldMod.Stored.maxParties; // the budget the convoy is launched under
            Tributaries.TestRevolt = false;
            try
            {
                for (int day = 0; day < Tuning.T.tributeIntervalDays; day++) Tributaries.DailyStep(comp, 1f, held);
            }
            finally
            {
                Tributaries.TestRevolt = null;
                LivingWorldMod.Stored.maxParties = maxParties;
            }
            WorldParty convoy = Convoy(held);
            bool onTheRoad = convoy != null && held.payments == 0;
            if (!onTheRoad)
            {
                (Map colony, bool reachable) = Tributaries.ColonyFor(t);
                problems.Add($"{c}: precondition missing: no tribute on the road after {Tuning.T.tributeIntervalDays} days (convoy {convoy != null}, {held.payments} payments, accrued {held.accruedSilver:F1}, "
                    + $"parties {WorldParty.All.Count} of {budget}, world parties {LivingWorldMod.Settings.worldParties}, no-party switch {Tributaries.TestNoParty}, colony {colony != null}, reachable {reachable}, rate {held.rate})");
            }
            else if (!convoy.cargo.Any(u => u > 0.0001f))
            {
                problems.Add($"{c}: precondition missing: the convoy carries silver only ({convoy.silver}); the goods of the payment are not under test");
                onTheRoad = false;
            }
            float paidBefore = held.paidTotal;
            float silverOnTheRoad = convoy?.silver ?? 0f;
            if (onTheRoad)
            {
                // A paid convoy in transit stops the preparation (it has no verifiable receipt here): the preparation refuses and the convoy stays whole...
                LivingWorldMod.PrepareForRemoval();
                Expect(c, !comp.preparedForRemoval, "the preparation prepared a save with a paid tribute convoy still on the road");
                Expect(c, Convoy(held) == convoy && !convoy.Destroyed && held.payments == 0 && convoy.silver >= silverOnTheRoad - 0.01f,
                    $"the refusal did not leave the convoy intact ({held.payments} payments, destroyed {convoy.Destroyed}, silver {convoy.silver:F1} of {silverOnTheRoad:F1})");
                // ...and its own worker delivers it once it arrives; only then can the preparation go through.
                Arrive(convoy);
                Expect(c, held.payments == 1 && Convoy(held) == null, $"the convoy did not deliver on arrival ({held.payments} payments, {WorldParty.All.Count(p => p.kind == LWPartyDefOf.LW_Tribute && p.recordId == held.id)} convoys left)");
            }
            // Both letters of a free town's war are open: the preparation answers them without their defaults.
            foreach (string bad in PrepareWithLetters(c, held, t, LivingWorldMod.PrepareForRemoval)) problems.Add(bad);
            if (onTheRoad)
            {
                Expect(c, held.payments == 1 && !WorldParty.All.Any(p => p.kind == LWPartyDefOf.LW_Tribute), $"tribute on the road was not delivered by the preparation ({held.payments} payments, {WorldParty.All.Count(p => p.kind == LWPartyDefOf.LW_Tribute)} convoys left)");
                // The goods the convoy carried arrived with its silver (the record counts silver and goods together).
                Expect(c, held.paidTotal - paidBefore > silverOnTheRoad + 0.01f, $"the goods of the tribute on the road were not delivered by the preparation (paid {held.paidTotal - paidBefore:F1}, silver on the road {silverOnTheRoad:F1})");
            }
            Expect(c, !comp.tributaries.Contains(yielded) && comp.tributaries.Contains(held), "a yielded record survived the preparation, or a held one did not");
            Expect(c, !LivingWorldMod.Settings.tributaries && !Tributaries.Enabled && comp.preparedForRemoval, "the subsystem is still on in a prepared save");
            Faction third = Find.FactionManager.AllFactionsListForReading.FirstOrDefault(f => FactionState.IsSimulated(f) && f != client && f.loadID != held.oldFactionId);
            if (third != null) t.SetFaction(third);
            comp.preparedForRemoval = false; // "Re-enable"
            Tributaries.Reconcile(comp);
            if (third != null) Expect(c, held.state == TributaryState.Lost, $"re-enabling left a town another faction owns {held.state}");
            Expect(c, LivingWorldMod.Settings.tributaries == LivingWorldMod.Stored.tributaries, "the settings in effect are not the player's after re-enabling");
        }
    }
}
