using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Verse;
using Defeat = LivingWorld.Patch_SettlementDefeatUtility_CheckDefeated;

namespace LivingWorld.Testing;

[HarmonyPatch(typeof(LegendChecks), nameof(LegendChecks.Register))]
internal static class AuditLChecks
{
    private static void Postfix()
    {
        if (AutoTest.Plan != "deephistory") return;
        Log.Message("[LivingWorld:test] auditL registered L1 L2 L3 deephistory");
        // The assault consumes a town. Use the disposable world after the last regular check and save.
        AutoTest.AfterReload.Add(() => AutoTest.Checks.Add(Run));
    }

    private static IEnumerable<string> Run()
    {
        var c = LivingWorldComponent.Instance;
        var errors = new List<string>();
        int cases = 0;
        void Case(string id, Action test)
        {
            Rand.PushState();
            try { test(); cases++; }
            catch (Exception ex) { errors.Add($"auditL {id}: {ex}"); }
            finally { Rand.PopState(); }
        }
        var states = c.livingStates.Where(s => Diplomacy.Diplomatic(s.faction) && s.settlements.Any(t => t.Active)).ToList();
        var pair = (from x in states from y in states
                    where KnowHow.CanLearn(x) && KnowHow.Effective(x.faction) < KnowHow.Effective(y.faction)
                    select (x, y)).FirstOrDefault();
        if (pair.x == null || states.Count < 3)
            errors.Add("auditL L1/L3 SKIP needs three diplomatic factions, including a learner and an advanced counterpart");
        else
        {
            var a = pair.x;
            var b = pair.y;
            var ab = a.faction.RelationWith(b.faction);
            var ba = b.faction.RelationWith(a.faction);
            var relations = (ab.kind, ab.baseGoodwill, ba.kind, ba.baseGoodwill);
            var prior = (c.wars, c.warsSeeded, c.chronicle, c.legends, c.nextLegendId, c.IdHighWater, a.warWeariness, b.warWeariness);
            try
            {
                c.chronicle = new ChronicleLog();
                c.legends = new List<LegendRecord>();
                c.wars = new List<War>();
                ab.kind = ba.kind = FactionRelationKind.Hostile;
                ab.baseGoodwill = ba.baseGoodwill = -100;
                Case("L1", () => Peace(c, a.faction, b.faction, states.First(s => s != a && s != b).faction, errors));
                ab.kind = ba.kind = FactionRelationKind.Hostile;
                ab.baseGoodwill = ba.baseGoodwill = -100;
                Case("L3", () => Contact(c, a, b, errors));
            }
            finally
            {
                (ab.kind, ab.baseGoodwill, ba.kind, ba.baseGoodwill) = relations;
                (c.wars, c.warsSeeded, c.chronicle, c.legends, c.nextLegendId, _, a.warWeariness, b.warWeariness) = prior;
                AccessTools.Field(typeof(LivingWorldComponent), "nextId").SetValue(c, prior.IdHighWater);
            }
        }
        Case("L2", () => Assault(c, errors));
        Log.Message($"[LivingWorld:test] auditL cases={cases}/3 errors={errors.Count}");
        if (cases != 3) errors.Add("auditL incomplete cases");
        return errors;
    }

    private static void Peace(LivingWorldComponent c, Faction a, Faction b, Faction ally, List<string> errors)
    {
        using var clock = SimClock.History(-GenDate.TicksPerDay);
        int declaration = c.chronicle.Record(LWChronicleDefOf.LW_WarDeclared, "war", a, b).id;
        var war = new War { factionA = a.loadID, factionB = b.loadID, startTicks = SimClock.Now - 3 * GenDate.TicksPerYear, chronicleId = declaration };
        var friend = new War { factionA = ally.loadID, factionB = b.loadID, startTicks = SimClock.Now, chronicleId = declaration };
        var quiet = new War { factionA = ally.loadID, factionB = a.loadID, startTicks = SimClock.Now, chronicleId = declaration };
        c.wars.Add(war);
        c.wars.Add(friend);
        c.wars.Add(quiet);
        c.chronicle.Record(LWChronicleDefOf.LW_SettlementCaptured, "capture", a, b, causeId: declaration);
        c.chronicle.Record(LWChronicleDefOf.LW_SettlementReclaimed, "retake", b, a, causeId: declaration);
        c.chronicle.Record(LWChronicleDefOf.LW_SettlementRazed, "raze", a, b, causeId: declaration);
        c.chronicle.Record(LWChronicleDefOf.LW_SettlementCaptured, "other war", a, b, causeId: declaration + 100);
        c.chronicle.Record(LWChronicleDefOf.LW_SettlementCaptured, "ally capture", ally, b, causeId: declaration);
        Envoys.Apply(c, a, b, EnvoyMission.Peace);
        if (war.Active || c.chronicle.entries.Count(e => e.def == LWChronicleDefOf.LW_PeaceMade && e.causeId == declaration) != 1
            || c.chronicle.entries.Any(e => e.def == LWChronicleDefOf.LW_WarEnded))
            errors.Add("auditL L1 envoy did not close the war with exactly one peace entry");
        if (c.legends.Count(r => r.kind == LegendKind.War && r.factionA == a.loadID && r.factionB == b.loadID && r.detail == "towns:3") != 1)
            errors.Add("auditL L1 negotiated war missing towns:3 milestone");
        Diplomacy.EndWar(friend, null);
        if (c.legends.Count(r => r.kind == LegendKind.War && r.factionA == ally.loadID && r.factionB == b.loadID && r.detail == "towns:1") != 1)
            errors.Add("auditL L1 ally should have only its own capture under the shared declaration");
        Diplomacy.EndWar(quiet, null); // shared declaration but no events between these factions
        Diplomacy.EndWar(war, null);
        if (c.legends.Count(r => r.kind == LegendKind.War) != 2) errors.Add("auditL L1 wrong number of war milestones");
    }

    private static int additions;
    private static void CountTrade() => additions++;

    private static void Contact(LivingWorldComponent c, FactionState learner, FactionState teacher, List<string> errors)
    {
        var a = learner.faction;
        var b = teacher.faction;
        var settings = LivingWorldMod.Stored;
        var switches = (settings.simulateEconomy, settings.simulateDiplomacy, settings.simulateWarfare, settings.factionsLearn, settings.pace);
        var towns = c.activeSettlements.ToList();
        var living = c.livingStates.ToList();
        var old = (c.factionStates, c.tradeLinks);
        var harmony = new Harmony(LivingWorldStartup.HarmonyId + ".auditL3");
        var target = AccessTools.Method(typeof(Diplomacy), nameof(Diplomacy.AddTrade));
        var lastEra = AccessTools.Field(typeof(KnowHow), "lastEraYear");
        object year = lastEra.GetValue(null);
        try
        {
            (settings.simulateEconomy, settings.simulateDiplomacy, settings.simulateWarfare, settings.factionsLearn, settings.pace) = (true, false, false, true, 1f);
            c.livingStates.Clear();
            c.livingStates.AddRange(new[] { learner, teacher });
            c.activeSettlements.Clear();
            c.activeSettlements.Add(learner.settlements.First(t => t.Active));
            c.activeSettlements.Add(teacher.settlements.First(t => t.Active));
            c.spatial.Rebuild(c.activeSettlements);
            c.wars.Clear();
            c.wars.Add(new War { factionA = a.loadID, factionB = b.loadID });
            c.tradeLinks = new List<PairValue>();
            harmony.Patch(target, postfix: new HarmonyMethod(typeof(AuditLChecks), nameof(CountTrade)));
            additions = 0;
            Diplomacy.AddTrade(a, b, 100);
            if (additions != 1 || !a.HostileTo(b) || !b.HostileTo(a)) errors.Add("auditL L3 trade counter or hostile pair not established");
            additions = 0;
            float expected = 100;
            int first = -1;
            // No world tick, so no delivery in flight can arrive. Only these two enemy towns can seek a deal.
            for (int day = 1; day <= 200; day++)
            {
                Trade.DailyStep(c, 1f);
                Diplomacy.DailyStep(c, 1f);
                expected *= 0.97f;
                if (expected < 1f) expected = 0;
                if (first < 0 && Math.Abs(Diplomacy.TradeBetween(c, a, b) - expected) > 0.001f) first = day;
            }
            Log.Message($"[LivingWorld:test] auditL L3 steps=200 additions={additions} firstMismatch={first} retained={c.tradeLinks.Count}");
            if (first >= 0 || additions != 0 || c.tradeLinks.Count != 0)
                errors.Add($"auditL L3 stale trade link, first mismatch day {first}, additions {additions}");
            lastEra.SetValue(null, LegendRecords.YearNow());
            float Learn()
            {
                var copy = new FactionState { faction = a, factionId = a.loadID, techProgress = 0.25f, techBonus = learner.techBonus };
                copy.settlements.Add(c.activeSettlements[0]);
                c.factionStates = new List<FactionState> { copy };
                KnowHow.DailyStep(c, 1f);
                return copy.techProgress;
            }
            float actual = Learn();
            c.tradeLinks.Clear();
            float control = Learn();
            Diplomacy.AddTrade(a, b, 100);
            float linked = Learn();
            Log.Message($"[LivingWorld:test] auditL L3 learned={actual:R} empty={control:R} linked={linked:R}");
            if (additions != 1 || linked <= control) errors.Add("auditL L3 positive contact did not increase learning");
            if (actual != control) errors.Add($"auditL L3 next learning {actual:R} differs from no contact {control:R}");
        }
        finally
        {
            harmony.Unpatch(target, HarmonyPatchType.All, harmony.Id);
            lastEra.SetValue(null, year);
            (settings.simulateEconomy, settings.simulateDiplomacy, settings.simulateWarfare, settings.factionsLearn, settings.pace) = switches;
            (c.factionStates, c.tradeLinks) = old;
            c.livingStates.Clear();
            c.livingStates.AddRange(living);
            c.activeSettlements.Clear();
            c.activeSettlements.AddRange(towns);
            c.spatial.Rebuild(c.activeSettlements);
            Trade.CachePrices(c);
        }
    }

    // Exercise the post-destruction boundary with distinct receivers so Claim must fire in every case.
    private static void DeedBoundary(LivingWorldComponent c, Settlement original, Faction asker, bool war, bool already, List<string> errors)
    {
        var victim = original.Faction;
        var fs = c.ExistingStateFor(victim);
        var town = (Settlement)WorldObjectMaker.MakeWorldObject(original.def);
        town.Tile = original.Tile;
        town.Name = original.Label;
        town.SetFaction(victim);
        var snapshot = new Defeat.DefeatState { town = town, faction = victim, tile = town.Tile, label = town.Label, wasDefeated = already };
        var next = AccessTools.Field(typeof(LivingWorldComponent), "nextId");
        var reported = AccessTools.Field(typeof(LivingWorldComponent), "reportedIdFailure");
        var index = (Dictionary<int, FactionState>)AccessTools.Field(typeof(LivingWorldComponent), "stateById").GetValue(c);
        var old = (c.factionStates, c.wars, c.warRequests, c.chronicle, c.legends, c.nextLegendId, c.IdHighWater, victim.defeated,
            fs.retiredYear, fs.grievances, HistoryTotals.Defeated, warned: reported.GetValue(c));
        var home = Neighbourhood.Home;
        // The first drop can create the map's list for this def. Requery it after the callback.
        List<Thing> Pods() => home.listerThings.ThingsOfDef(asker.def.dropPodIncoming ?? ThingDefOf.DropPodIncoming);
        var existing = Pods().ToHashSet();
        bool kept = victim.leader != null && Find.WorldPawns.ForcefullyKeptPawns.Contains(victim.leader);
        var revenge = c.revenge.ToList();
        try
        {
            c.chronicle = new ChronicleLog();
            c.legends = new List<LegendRecord>();
            c.wars = new List<War>();
            c.warRequests = new List<WarRequest>();
            fs.grievances = new List<Grievance>();
            fs.retiredYear = -1;
            if (war) c.wars.Add(new War { factionA = victim.loadID, factionB = asker.loadID, nameA = victim.Name, nameB = asker.Name });
            var request = Demands.AddWarRequest(asker, town, 400, 30);
            AccessTools.Field(typeof(WorldObject), "destroyed").SetValue(town, true);
            victim.defeated = true;
            if (!already) next.SetValue(c, int.MaxValue - 1);
            else
            {
                // A saved row before the first full rebuild must receive the grudge without creating another treasury.
                c.factionStates = c.factionStates.ToList();
                index.Remove(victim.loadID);
            }
            reported.SetValue(c, true); // no ID warning message from a temporary high-water mark
            Defeat.Postfix(town, snapshot, true);
            Defeat.Postfix(town, snapshot, true);
            int deeds = c.chronicle.entries.Count(e => e.def == LWChronicleDefOf.LW_PlayerDestroyedSettlement);
            int silver = Pods().Except(existing).OfType<Skyfaller>().SelectMany(p => p.innerContainer.OfType<ActiveTransporter>())
                .SelectMany(p => p.Contents.innerContainer).Where(t => t.def == ThingDefOf.Silver).Sum(t => t.stackCount);
            int falls = c.legends.Count(r => r.kind == LegendKind.Fall && r.factionA == victim.loadID);
            string result = $"war={war} already={already} deeds={deeds} done={request.done} silver={silver} falls={falls} retired={fs.retiredYear}";
            Log.Message("[LivingWorld:test] auditL L2 " + result);
            if (c.factionStates.Count(s => s.factionId == victim.loadID) != 1)
                errors.Add("auditL L2 duplicated a saved victim before indexing");
            if (deeds != 1 || !request.done || silver != request.reward || Diplomacy.GrudgeAgainst(fs, Faction.OfPlayer) != 50f
                || (!already && (c.IdHighWater != int.MaxValue || c.wars.Any(w => w.Active)))
                || falls != (already ? 0 : 1) || fs.retiredYear != (already ? -1 : LegendRecords.YearNow()))
                errors.Add("auditL L2 deed boundary " + result);
        }
        finally
        {
            foreach (var pod in Pods().Except(existing).ToList()) pod.Destroy();
            index[victim.loadID] = fs;
            (c.factionStates, c.wars, c.warRequests, c.chronicle, c.legends, c.nextLegendId, _, victim.defeated,
                fs.retiredYear, fs.grievances, HistoryTotals.Defeated, _) = old;
            next.SetValue(c, old.IdHighWater);
            reported.SetValue(c, old.warned);
            c.revenge.Clear();
            c.revenge.AddRange(revenge);
            if (kept) Find.WorldPawns.ForcefullyKeptPawns.Add(victim.leader);
        }
    }

    private static void Assault(LivingWorldComponent c, List<string> errors)
    {
        Settlement town = c.activeSettlements.Where(t => t.Active).Select(t => t.Settlement)
            .FirstOrDefault(t => !SettlementOps.Protected(t) && t.Faction.HostileTo(Faction.OfPlayer) && Tributaries.Offerable(t) && Tributaries.CannotHold(t) == null);
        if (town == null) { errors.Add("auditL L2 SKIP no eligible hostile settlement"); return; }
        var loser = town.Faction;
        var fs = c.ExistingStateFor(loser);
        var tile = town.Tile;
        var index = (Dictionary<int, FactionState>)AccessTools.Field(typeof(LivingWorldComponent), "stateById").GetValue(c);
        var before = (Tributaries.TestChoice, loser.defeated, c.factionStates, HistoryTotals.Defeated, c.legends, c.nextLegendId);
        var asker = c.livingStates.Select(s => s.faction).FirstOrDefault(f => Diplomacy.Diplomatic(f) && f != loser && !f.HostileTo(Faction.OfPlayer));
        if (asker == null || Neighbourhood.Home == null) { errors.Add("auditL L2 SKIP no live issuer or home"); return; }
        var relations = Find.FactionManager.AllFactionsListForReading.Where(f => !f.IsPlayer)
            .SelectMany(f => new[] { f.RelationWith(Faction.OfPlayer, true), Faction.OfPlayer.RelationWith(f, true) })
            .Where(r => r != null).Select(r => (r, r.baseGoodwill, r.kind)).ToArray();
        var towns = Find.WorldObjects.Settlements;
        var original = towns.ToList();
        var held = c.tributaries.ToList();
        var kept = loser.leader != null && Find.WorldPawns.ForcefullyKeptPawns.Contains(loser.leader);
        var testProblems = Tributaries.TestProblems.ToList();
        var living = c.livingStates.ToList();
        var assault = TributaryChecks.Attack(town);
        int start = c.nextLegendId, entry = c.IdHighWater;
        int Deeds() => c.chronicle.entries.Count(e => e.id >= entry && e.def == LWChronicleDefOf.LW_PlayerDestroyedSettlement);
        try
        {
            // Vanilla determines the last base by this list. Scope that view to the duration of the checks.
            towns.RemoveAll(t => t != town && t.Faction == loser);
            DeedBoundary(c, town, asker, false, false, errors);
            DeedBoundary(c, town, asker, true, false, errors);
            DeedBoundary(c, town, asker, false, true, errors);
            Tributaries.TestChoice = HoldChoice.Hold;
            SettlementDefeatUtility.CheckDefeated(town);
            if (town.Destroyed || !c.tributaries.Any(r => r.settlementId == town.ID && r.state == TributaryState.Yielded)
                || c.nextLegendId != start || Deeds() != 0) errors.Add("auditL L2 hold control did not keep the town without a deed");
            c.tributaries.RemoveAll(r => r.settlementId == town.ID);
            Tributaries.TestChoice = HoldChoice.Raze;
            loser.defeated = true;
            if (!Defeat.Prefix(town, out var prior) || prior?.wasDefeated != true) errors.Add("auditL L2 prefix missed prior defeat");
            loser.defeated = false;
            bool allowed = Defeat.Prefix(town, out var snapshot);
            if (!allowed || snapshot == null || loser.defeated || SettlementOps.SettlementCount(loser) != 1)
            {
                errors.Add("auditL L2 last-base prefix not reached");
                return;
            }
            // A simulatable faction that had no saved row, before the first index rebuild.
            c.factionStates = c.factionStates.Where(s => s.factionId != loser.loadID).ToList();
            index.Remove(loser.loadID);
            c.livingStates.Remove(fs);
            c.legends = new List<LegendRecord>();
            SettlementDefeatUtility.CheckDefeated(town);
            int after = c.IdHighWater;
            var saved = c.ExistingStateFor(loser);
            if (saved == null || c.factionStates.Count(s => s.factionId == loser.loadID) != 1 || !c.factionStates.Contains(saved))
            {
                errors.Add("auditL L2 expected one newly indexed state");
                return;
            }
            int cause = LegendRecords.FallOf(c, loser.loadID);
            void CheckRecords(string phase)
            {
                var falls = c.legends.Where(r => r.kind == LegendKind.Fall && r.factionA == loser.loadID).ToList();
                if (falls.Count != 1 || falls[0].factionB != Faction.OfPlayer.loadID || falls[0].detail != "Razed"
                    || cause < start || falls[0].id != cause || LegendRecords.FallOf(c, saved.factionId) != cause
                    || c.legends.Count(r => r.kind == LegendKind.Ruin && r.factionA == loser.loadID && r.tile == tile.tileId && r.factionB == Faction.OfPlayer.loadID) != 1)
                    errors.Add($"auditL L2 {phase} falls={falls.Count}, expected one player raze and matching restoration cause {cause}");
                if (saved.factionId != loser.loadID || saved.retiredYear != LegendRecords.YearNow())
                    errors.Add($"auditL L2 {phase} unseeded retirement year={saved.retiredYear}");
            }
            CheckRecords("assault");
            Defeat.Postfix(town, snapshot, true);
            CheckRecords("replay");
            if (!town.Destroyed || !loser.defeated || !Find.WorldObjects.AnyDestroyedSettlementAt(tile) || c.IdHighWater != after || Deeds() != 1)
                errors.Add("auditL L2 vanilla defeat or replay did not yield exactly one deed");
            if ((loser.leader != null && Find.WorldPawns.ForcefullyKeptPawns.Contains(loser.leader))
                || c.wars.Any(w => w.Active && w.Involves(loser.loadID))) errors.Add("auditL L2 defeated faction was not retired");
            // Scribe only the affected records. Resolve FallOf against each newly loaded list.
            for (int pass = 1; pass <= 2; pass++)
            {
                Reload(ref saved, ref c.legends);
                CheckRecords($"load {pass}");
            }
            Log.Message($"[LivingWorld:test] auditL L2 defeated={loser.defeated} deeds={Deeds()} restorationCause={cause} loads=2");
        }
        finally
        {
            Tributaries.TestChoice = before.TestChoice;
            Tributaries.TestProblems.Clear();
            Tributaries.TestProblems.AddRange(testProblems);
            c.tributaries.Clear();
            c.tributaries.AddRange(held);
            towns.Clear();
            towns.AddRange(original.Where(t => !t.Destroyed));
            TributaryChecks.Leave(assault);
            loser.defeated = before.defeated;
            c.factionStates = before.factionStates;
            index[loser.loadID] = fs;
            c.livingStates.Clear();
            c.livingStates.AddRange(living);
            c.legends = before.legends;
            c.nextLegendId = before.nextLegendId;
            HistoryTotals.Defeated = before.Defeated;
            if (kept) Find.WorldPawns.ForcefullyKeptPawns.Add(loser.leader);
            foreach (var (r, goodwill, kind) in relations) (r.baseGoodwill, r.kind) = (goodwill, kind);
        }
    }

    private static void Reload(ref FactionState fs, ref List<LegendRecord> records)
    {
        string path = Path.GetTempFileName();
        try
        {
            Scribe.saver.InitSaving(path, "Block");
            try
            {
                Scribe_Deep.Look(ref fs, "state");
                Scribe_Collections.Look(ref records, "records", LookMode.Deep);
            }
            finally { Scribe.saver.FinalizeSaving(); }
            fs = null;
            records = null;
            Scribe.loader.InitLoading(path);
            try
            {
                Scribe_Deep.Look(ref fs, "state");
                Scribe_Collections.Look(ref records, "records", LookMode.Deep);
            }
            finally { Scribe.loader.FinalizeLoading(); }
        }
        finally { File.Delete(path); }
    }
}
