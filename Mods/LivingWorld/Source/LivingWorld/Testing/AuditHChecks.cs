using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using System.Text.RegularExpressions;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Verse;
using Verse.AI.Group;
using Stopwatch = System.Diagnostics.Stopwatch;

namespace LivingWorld.Testing;

[HarmonyPatch(typeof(WorldChecks), nameof(WorldChecks.Register))]
internal static class AuditHChecks
{
    private static readonly List<string> failures = new();
    private static int count, expected;
    private static PlanetTile only;
    private static int probes;

    private static void Postfix()
    {
        switch (AutoTest.Plan)
        {
            case "ages": expected = 2; break;
            case "demands": expected = 6; break;
            case "stress": expected = 4; break;
            default: return;
        }
        Log.Message($"[LivingWorld:test] auditH registered {AutoTest.Plan} expected={expected}");
        AutoTest.Checks.Add(() =>
        {
            var comp = LivingWorldComponent.Instance;
            var restore = NoticesChecks.SnapshotTributePresentation();
            Rand.PushState(355);
            try
            {
                if (AutoTest.Plan == "demands") DemandsCases(comp);
                else if (AutoTest.Plan == "ages")
                {
                    Ruins(comp);
                    Exhaustion(comp);
                }
                else Bench();
            }
            finally { restore(); Rand.PopState(); }
            return failures.Concat(PrisonerChecks.AuditCount("H", count, expected));
        });
    }

    private static void Check(bool ok, string issue)
    {
        if (!ok) failures.Add(issue);
    }

    private static void Restrict(PlanetTile tile, ref bool __result)
    {
        probes++;
        __result &= tile == only;
    }

    private static Harmony Rig() => new(LivingWorldStartup.HarmonyId + ".renewalCheck");

    private static ChoiceLetter_RulerAudience Audience(Faction f, AudienceProposal proposal, int amount = 0)
    {
        var l = (ChoiceLetter_RulerAudience)LetterMaker.MakeLetter(LWLetterDefOf.LW_RulerAudience);
        l.faction = f;
        l.proposal = proposal;
        l.giftSilver = amount;
        l.Label = l.Text = "Audience";
        l.StartTimeout(GenDate.TicksPerDay);
        Find.LetterStack.ReceiveLetter(l);
        return l;
    }

    private static void Moot(ChoiceLetter_RulerAudience l, string id)
    {
        var pawn = Neighbourhood.Home.mapPawns.FreeColonists.First(p => p.needs?.mood != null);
        l.objectors.Add(pawn.thingIDNumber);
        var memories = pawn.needs.mood.thoughts.memories.Memories;
        var deeds = LivingWorldComponent.Instance.deeds;
        var before = (l.faction.PlayerGoodwill, memories.Count, deeds.Count, RulerAudience.StatAccepted);
        l.Choices.First().action();
        bool closed = l.answered && l.ArchivedOnly;
        Find.LetterStack.RemoveLetter(l);
        Check(closed && before == (l.faction.PlayerGoodwill, memories.Count, deeds.Count, RulerAudience.StatAccepted),
            id + " moot acceptance remained pending or applied consequences");
    }

    private static ChoiceLetter_RulerAudience ArchivedCopy(ChoiceLetter_RulerAudience letter)
    {
        var path = Path.GetTempFileName();
        try
        {
            Scribe.saver.InitSaving(path, "Block");
            try { Scribe_Deep.Look(ref letter, "letter"); }
            finally { Scribe.saver.FinalizeSaving(); }
            ChoiceLetter_RulerAudience copy = null;
            Scribe.loader.InitLoading(path);
            try
            {
                var directory = (LoadedObjectDirectory)AccessTools.Field(typeof(CrossRefHandler), "loadedObjectDirectory")
                    .GetValue(Scribe.loader.crossRefs);
                directory.RegisterLoaded(letter.faction);
                Scribe_Deep.Look(ref copy, "letter");
            }
            finally { Scribe.loader.FinalizeLoading(); }
            return copy;
        }
        finally { File.Delete(path); }
    }

    private static void Ruins(LivingWorldComponent comp)
    {
        var fs = comp.factionStates.First(f => f.faction is { defeated: false, def.permanentEnemy: false } &&
            f.settlements.Any(s => s.Active && s.Settlement.Faction == f.faction) && !Tributaries.IsClient(f.faction)
            && PartyBudget.CountOf(LWPartyDefOf.LW_Settlers, f.faction) == 0);
        var origin = fs.settlements.First(s => s.Active && s.Settlement.Faction == fs.faction);
        var pos = origin.Settlement.Tile;
        var settings = LivingWorldMod.Stored;
        var old = (settings.allowExpansion, settings.borders, settings.maxParties, comp.initialAvgSettlements,
            origin.population, origin.prosperity, origin.famineDays, fs.treasury, fs.goal, Expansion.StatSettleRejected);
        var towns = fs.settlements.ToArray();
        var all = comp.factionStates;
        var rig = Rig();
        DestroyedSettlement ruin = null;
        Settlement neighbor = null;
        try
        {
            settings.allowExpansion = true;
            settings.borders = false;
            settings.maxParties = WorldParty.All.Count;
            comp.factionStates = new() { fs };
            fs.settlements.Clear();
            fs.settlements.Add(origin);
            origin.prosperity = 1;
            origin.population = origin.populationCapacity + 100;
            origin.famineDays = 0;
            fs.treasury = 10000;
            var cells = new List<PlanetTile>();
            Territory.PassableWithin(pos, 12, cells);
            var adjacent = new List<PlanetTile>();
            only = cells.First(t =>
            {
                float distance = Find.WorldGrid.ApproxDistanceInTiles(t, pos);
                if (distance < 4 || distance > 10 || !TileFinder.IsValidTileForNewSettlement(t) ||
                    Find.WorldObjects.AnyWorldObjectAt(t) || !Find.WorldReachability.CanReach(pos, t)) return false;
                t.Layer.GetTileNeighbors(t, adjacent);
                return adjacent.Any(n => TileFinder.IsValidTileForNewSettlement(n) && !Find.WorldObjects.AnyWorldObjectAt(n));
            });
            var beside = adjacent.First(n => TileFinder.IsValidTileForNewSettlement(n) && !Find.WorldObjects.AnyWorldObjectAt(n));
            ruin = (DestroyedSettlement)WorldObjectMaker.MakeWorldObject(only.LayerDef.DestroyedSettlementWorldObjectDef);
            ruin.Tile = only;
            ruin.SetFaction(fs.faction);
            Find.WorldObjects.Add(ruin);
            rig.Patch(AccessTools.Method(typeof(Territory), nameof(Territory.CanFound)),
                postfix: new HarmonyMethod(typeof(AuditHChecks), nameof(Restrict)));
            Check(Expansion.TryFindSite(fs.faction, pos, out var selected) && selected == only, "H1 setup ruin not selected");
            neighbor = SettlementOps.Found(fs.faction, beside, 100);
            float people = origin.population;
            probes = 0;
            Expansion.DailyStep(comp, 1000);
            Check(probes > 0 && ruin.Spawned && fs.treasury == 10000 && origin.population == people,
                $"H1 failed instant founding probes={probes} ruin={ruin.Spawned} balance={fs.treasury} population={origin.population}/{people}");
            if (!ruin.Spawned)
            {
                ruin = (DestroyedSettlement)WorldObjectMaker.MakeWorldObject(only.LayerDef.DestroyedSettlementWorldObjectDef);
                ruin.Tile = only;
                ruin.SetFaction(fs.faction);
                Find.WorldObjects.Add(ruin);
            }
            Check(Expansion.Settle(comp, fs.faction, origin.Settlement, selected, 70) == null && ruin.Spawned,
                "H1 new adjacent base destroyed selected ruin");
            settings.allowExpansion = false;
            fs.goal = RulerGoalKind.Expand;
            Moot(Audience(fs.faction, AudienceProposal.SettleNearby), "H1");
            count++;
        }
        finally
        {
            rig.UnpatchAll(rig.Id);
            if (neighbor?.Spawned == true) neighbor.Destroy();
            if (ruin?.Spawned == true) ruin.Destroy();
            comp.factionStates = all;
            fs.settlements.Clear();
            fs.settlements.AddRange(towns);
            (settings.allowExpansion, settings.borders, settings.maxParties, comp.initialAvgSettlements,
                origin.population, origin.prosperity, origin.famineDays, fs.treasury, fs.goal, Expansion.StatSettleRejected) = old;
        }
    }

    private static void Exhaustion(LivingWorldComponent comp)
    {
        var surface = Find.WorldGrid.Surface;
        var hills = Enumerable.Range(0, surface.TilesCount).Select(i => surface[i].hilliness).ToArray();
        var zero = surface[0];
        var old = (zero.PrimaryBiome, comp.lastRenewalTick, LivingWorldMod.Stored.borders);
        int previous = Renewal.LastCandidateCount, arrivals = Renewal.StatArrivals;
        var factions = Find.FactionManager.AllFactionsListForReading;
        int n = factions.Count, leaders = factions.Count(f => f.leader != null);
        var def = DefDatabase<FactionDef>.AllDefs.First(d => d.minSettlementTemperatureChanceCurve == null && !d.hidden);
        try
        {
            LivingWorldMod.Stored.borders = false;
            for (int i = 0; i < hills.Length; i++) surface[i].hilliness = Hilliness.Impassable;
            using var clock = SimClock.History(-2 * GenDate.TicksPerYear);
            for (int year = 0; year < 2; year++)
            {
                clock.SetOffset((year - 2) * GenDate.TicksPerYear);
                Check(Renewal.Arrive(comp, def) == null && comp.lastRenewalTick == SimClock.Now && factions.Count == n &&
                    factions.Count(f => f.leader != null) == leaders && Renewal.StatArrivals == arrivals, $"H2 exhausted year {year} arrivals delta={Renewal.StatArrivals - arrivals}, changed factions {n}->{factions.Count} or leaders");
            }
            zero.PrimaryBiome = BiomeDefOf.TemperateForest;
            zero.hilliness = Hilliness.Flat;
            var method = AccessTools.Method(typeof(Renewal), "FindSite");
            if (method == null) { failures.Add("H2 missing FindSite"); return; }
            var search = method.CreateDelegate<Func<FactionDef, Map, PlanetTile>>();
            Check(TileFinder.IsValidTileForNewSettlement(zero.tile), "H2 SKIP zero invalid in fixture");
            Check(search(def, null) == zero.tile, "H2 valid zero rejected");
            var other = surface.Tiles.First(t => t != zero && !Find.WorldObjects.AnyWorldObjectAt(t.tile)
                && !Find.WorldObjects.AnySettlementBaseAtOrAdjacent(t.tile) && t.PrimaryBiome.canBuildBase
                && t.PrimaryBiome.implemented && t.PrimaryBiome.settlementSelectionWeight > 0);
            other.hilliness = Hilliness.Flat;
            Check(TileFinder.IsValidTileForNewSettlement(other.tile), "H2 second tile invalid");
            foreach (int failuresToForce in new[] { 1, 2 })
            {
                var attempts = new List<PlanetTile>();
                var result = Renewal.SearchSites(def, null, tile =>
                {
                    bool valid = TileFinder.IsValidTileForNewSettlement(tile);
                    Check(valid, "H2 candidate failed before forced rejection");
                    attempts.Add(tile);
                    return valid && attempts.Count > failuresToForce;
                });
                Log.Message($"[LivingWorld:test] auditH H2 reject={failuresToForce} hits={attempts.Count} result={result}");
                Check(attempts.Count == 2 && attempts.Distinct().Count() == 2 &&
                    (failuresToForce == 2 ? !result.Valid : result == attempts[1]), "H2 final rejection failed retry/exhaustion");
            }
            count++;
        }
        finally
        {
            Renewal.LastCandidateCount = previous;
            (zero.PrimaryBiome, comp.lastRenewalTick, LivingWorldMod.Stored.borders) = old;
            for (int i = 0; i < hills.Length; i++) surface[i].hilliness = hills[i];
        }
    }

    private static readonly List<int> issuers = new();
    private static void ObserveReward(Faction faction) => issuers.Add(faction?.loadID ?? -1);

    private static void DemandsCases(LivingWorldComponent comp)
    {
        var map = Neighbourhood.Home;
        var sides = comp.factionStates.Where(s => s.faction is { defeated: false, HasGoodwill: true, def.permanentEnemy: false }
            && s.settlements.Any(t => t.Active && t.Settlement.Faction == s.faction)).Take(3).ToArray();
        if (sides.Length < 3) { failures.Add("H3-H5 SKIP three factions unavailable"); return; }
        var fs = sides[0];
        var issuer = fs.faction;
        var town = fs.settlements.First(t => t.Active && t.Settlement.Faction == issuer).Settlement;
        var relations = sides.SelectMany(s => new[] { s.faction.RelationWith(Faction.OfPlayer), Faction.OfPlayer.RelationWith(s.faction) })
            .Select(r => (r, r.kind, r.baseGoodwill)).ToArray();
        void Stance(Faction f, int goodwill)
        {
            foreach (var r in new[] { f.RelationWith(Faction.OfPlayer), Faction.OfPlayer.RelationWith(f) })
            {
                r.kind = goodwill < 0 ? FactionRelationKind.Hostile : FactionRelationKind.Neutral;
                r.baseGoodwill = goodwill;
            }
        }
        var old = (comp.warRequests, comp.revenge, fs.treasury, comp.lastWarRequestTick, comp.lastTributeTick, RulerAudience.StatAccepted);
        var restore = PrisonerChecks.SilverSnapshot(map);
        var falling = map.listerThings.AllThings.OfType<Skyfaller>().ToHashSet();
        var history = comp.chronicle.Snapshot();
        var truces = AccessTools.FieldRefAccess<LivingWorldComponent, Dictionary<int, int>>("tributeTruces");
        var prior = truces(comp);
        var rig = Rig();
        try
        {
            comp.warRequests = new();
            comp.revenge = new();
            truces(comp) = new();
            fs.treasury = 10000;
            BridgeChecks.Stock(map, ThingDefOf.Silver, 100);
            int balance = Demands.ColonySilver(map);
            Stance(issuer, -100);
            var pay = Demands.ForceTribute(issuer, town, 10);
            var click = pay.Choices.First().action;
            var timeout = Demands.ForceTribute(issuer, town, 10);
            Stance(issuer, 0);
            click();
            Find.LetterStack.RemoveLetter(timeout);
            Check(pay.answered && timeout.answered && balance == Demands.ColonySilver(map) && fs.treasury == 10000 &&
                !comp.TributeTruce(issuer) && comp.revenge.Count == 0, "H3 peace still paid or scheduled revenge");
            comp.revenge.Clear();
            Stance(issuer, -100);
            var defeated = Demands.ForceTribute(issuer, town, 10);
            issuer.defeated = true;
            Find.LetterStack.RemoveLetter(defeated);
            issuer.defeated = false;
            Check(comp.revenge.Count == 0, "H3 defeated issuer reprisal");
            Difficulty difficulty = Find.Storyteller.difficulty;
            bool threats = difficulty.allowBigThreats;
            try
            {
                float scale = difficulty.threatScale;
                try
                {
                    foreach (float testScale in new[] { 0f, 0.3f, 1.55f })
                    {
                        difficulty.threatScale = Math.Max(1f, testScale);
                        float expected;
                        using (Rand.Block(71)) expected = StorytellerUtility.DefaultThreatPointsNow(map);
                        difficulty.threatScale = testScale;
                        using (Rand.Block(71)) Check(Demands.TributePoints(map) == expected && difficulty.threatScale == testScale, "H3 tribute threat scale " + testScale);
                    }
                }
                finally { difficulty.threatScale = scale; }
                comp.lastTributeTick = FactionState.Never;
                difficulty.allowBigThreats = true;
                Check(!Demands.TributeDue(comp, 5 * GenDate.TicksPerDay), "H3 a colony of five days can be asked for tribute");
                Check(Demands.TributeDue(comp, 31 * GenDate.TicksPerDay), "H3 nobody asks a colony of 31 days for tribute");
                difficulty.allowBigThreats = false;
                Check(!Demands.TributeDue(comp, 40 * GenDate.TicksPerDay), "H3 tribute is demanded where the difficulty sends no big threats");
            }
            finally { difficulty.allowBigThreats = threats; }
            count++;

            Check(Neighbourhood.InFirstDays(0) && Neighbourhood.InFirstDays(15 * GenDate.TicksPerDay - 1) && !Neighbourhood.InFirstDays(15 * GenDate.TicksPerDay),
                "H3 the colony's first days are not the first fifteen");

            // Danger "as vanilla": no demand, no raid of the world's own, and what was planned is called off.
            WorldDanger danger = LivingWorldMod.Stored.worldDanger;
            try
            {
                difficulty.allowBigThreats = true;
                comp.revenge.Clear();
                LivingWorldMod.Stored.worldDanger = WorldDanger.Standard;
                var crowded = Demands.ForceTribute(issuer, town, 10);
                var stalePay = crowded.Choices.First().action;
                comp.revenge.Add(new PendingRevenge { factionId = -2 });
                comp.revenge.Add(new PendingRevenge { factionId = -3 });
                stalePay();
                Check(crowded.answered && Demands.ColonySilver(map) == balance && !comp.TributeTruce(issuer), "H3 paid with both raid slots taken");
                comp.revenge.Clear();
                var waiting = Demands.ForceTribute(issuer, town, 10);
                Check(Revenge.Schedule(issuer, town.ID, -1) && comp.revenge.Count == 1, "H3 no reprisal can be planned with standard danger");
                Check(waiting.answered && !Find.LetterStack.LettersListForReading.Contains(waiting), "H3 demand survived its issuer scheduling another raid");
                string withdrawn = "LW_TributeWithdrawn".Translate(issuer.Name).Resolve();
                Check(Find.Archive.ArchivablesListForReading.OfType<Message>().Any(m => m.text == withdrawn), "H3 a demand was withdrawn without a word");
                comp.revenge.Clear();
                Demands.ForceTribute(issuer, town, 10).Refuse();
                string because = Bridge.RevengeIntro(comp.revenge.SingleOrDefault(), issuer, town)?.Resolve().StripTags();
                Check(comp.revenge.Count == 1 && comp.revenge[0].lw_tribute && because?.Contains("did not pay the tribute") == true, $"H3 the raid after a refused tribute gives another reason: {because}");
                Check(Bridge.RevengeIntro(new PendingRevenge { factionId = issuer.loadID }, issuer, town) == null, "H3 a ruler's own vengeance claims fallen people");
                Check(Bridge.RevengeIntro(new PendingRevenge { factionId = issuer.loadID, causeId = 1 }, issuer, town)?.Resolve().StripTags().Contains("avenge their fallen") == true, "H3 a vendetta for a deed lost its reason");
                foreach (var refused in Find.LetterStack.LettersListForReading.OfType<ChoiceLetter_TributeDemand>().Where(l => l.answered && l.faction == issuer).ToList())
                    Find.LetterStack.RemoveLetter(refused);
                comp.revenge.Clear();
                var postponed = Demands.SendTributeDemand(issuer, town, 10, timed: true);
                var open = Demands.SendTributeDemand(issuer, town, 10, timed: true);
                var payNow = open.Choices.First().action;
                comp.revenge.Add(new PendingRevenge { factionId = issuer.loadID, queued = true });
                var raid = new IncidentParms { faction = issuer, target = map, questTag = Revenge.QuestTag };
                Find.Storyteller.incidentQueue.Add(IncidentDefOf.RaidEnemy, Find.TickManager.TicksGame + 10, raid);
                LivingWorldMod.Stored.worldDanger = WorldDanger.AsVanilla;
                payNow();
                Check(balance == Demands.ColonySilver(map) && fs.treasury == 10000 && !comp.TributeTruce(issuer),
                    "H3 an open demand took silver after danger changed");
                Check(!Demands.TributeDue(comp, 40 * GenDate.TicksPerDay), "H3 tribute is demanded with danger as vanilla");
                Revenge.DangerChanged();
                Check(postponed.answered && !Find.LetterStack.LettersListForReading.Contains(postponed),
                    "H3 a postponed demand survived the danger change");
                foreach (QueuedIncident queued in Find.Storyteller.incidentQueue)
                    Check(queued.FiringIncident.parms != raid, "H3 a queued reprisal survived the danger change");
                Check(comp.revenge.Count == 0, "H3 a planned reprisal outlived the change to danger as vanilla");
                Check(!Revenge.Schedule(issuer, town.ID, -1) && !Revenge.ScheduleRescue(issuer, town.ID, 1) && comp.revenge.Count == 0, "H3 a reprisal or a rescue was planned with danger as vanilla");
                Check(Hostages.NextRescueTick(new PrisonerRecord { lw_since = 0 }) == -1, "H3 a rescue is announced with danger as vanilla");
                LivingWorldMod.Stored.worldDanger = WorldDanger.Standard;
                difficulty.allowBigThreats = false;
                Check(!Revenge.Schedule(issuer, town.ID, -1), "H3 a reprisal was planned without big threats");
            }
            finally
            {
                LivingWorldMod.Stored.worldDanger = danger;
                difficulty.allowBigThreats = threats;
                comp.revenge.Clear();
            }

            var a = sides[1].faction;
            var b = sides[2].faction;
            Stance(a, 40);
            Stance(b, 40);
            var stale = Demands.AddWarRequest(a, town, 100, 1);
            stale.enemyId = b.loadID;
            var first = Demands.AddWarRequest(a, town, 100, 1);
            var second = Demands.AddWarRequest(b, town, 175, 1);
            var duplicate = Audience(a, AudienceProposal.MarchWithUs);
            duplicate.targetId = town.ID;
            duplicate.enemyId = issuer.loadID;
            Moot(duplicate, "H4");
            Check(comp.warRequests.Count == 3 && a != b, "H4 duplicate march accepted or issuers identical");
            comp.warRequests.RemoveAll(r => r != stale && r != first && r != second);
            issuers.Clear();
            rig.Patch(AccessTools.Method(typeof(DropPodUtility), nameof(DropPodUtility.DropThingsNear)),
                prefix: new HarmonyMethod(typeof(AuditHChecks), nameof(ObserveReward)));
            int gainA = a.PlayerGoodwill + a.CalculateAdjustedGoodwillChange(Faction.OfPlayer, 25);
            int gainB = b.PlayerGoodwill + b.CalculateAdjustedGoodwillChange(Faction.OfPlayer, 25);
            for (int i = 0; i < 2; i++)
            {
                Demands.Notify_SettlementDestroyed(town.ID, issuer);
                var pods = PodSilver(map, falling);
                Check(issuers.SequenceEqual(new[] { a.loadID, b.loadID }) &&
                    first.done && second.done && a.PlayerGoodwill == gainA && b.PlayerGoodwill == gainB &&
                    pods.SequenceEqual(new[] { 100, 175 }),
                    $"H4 claim {i} pods={string.Join(",", pods)} goodwill={a.PlayerGoodwill}/{gainA} {b.PlayerGoodwill}/{gainB}");
            }
            Stance(a, 40);
            comp.lastWarRequestTick = comp.lastTributeTick = Find.TickManager.TicksGame;
            Demands.AddWarRequest(a, town, 100, -1);
            Demands.DailyCheck(comp);
            Check(a.PlayerGoodwill == 40 && comp.warRequests.Count == 0, $"H4 an unanswered request cost goodwill: {a.PlayerGoodwill} of 40, {comp.warRequests.Count} left");
            int broken = 40 + a.CalculateAdjustedGoodwillChange(Faction.OfPlayer, -RulerAudience.MarchGoodwill);
            Demands.AddWarRequest(a, town, 100, -1).promised = true;
            Demands.DailyCheck(comp);
            Check(broken < 40 && a.PlayerGoodwill == broken && comp.warRequests.Count == 0, $"H4 a broken promise: goodwill {a.PlayerGoodwill}, expected {broken}");
            count++;

            Stance(issuer, 0);
            fs.treasury = 10000;
            var letter = Audience(issuer, AudienceProposal.Gift, 200);
            using (var drop = new PackedDrop(map))
            {
                int silver = drop.Silver;
                letter.Choices.First().action();
                Check(drop.failures == 1 && drop.pins == 1, "H5 partial merge missing");
                Check(!letter.answered && drop.Silver == silver && fs.treasury == 10000 &&
                    Find.LetterStack.LettersListForReading.Contains(letter), "H5 packed gift consumed balance or letter");
            }
            int Silver() => map.listerThings.ThingsOfDef(ThingDefOf.Silver).Sum(t => t.stackCount);
            int start = Silver();
            var retry = letter.Choices.First().action;
            retry();
            retry();
            Find.LetterStack.RemoveLetter(letter);
            Check(letter.answered && fs.treasury == 9800 && Silver() == start + 200, "H5 gift did not retry exactly once");
            var timed = Audience(issuer, AudienceProposal.Gift, 200);
            timed.StartTimeout(0);
            var priorGift = (fs.treasury, Silver(), issuer.PlayerGoodwill, RulerAudience.StatAccepted);
            using (var drop = new PackedDrop(map))
            {
                Find.LetterStack.RemoveLetter(timed);
                Check(drop.failures == 1 && drop.pins == 1 && timed.answered, "H5 failed timeout not terminal");
            }
            var archived = ArchivedCopy(timed);
            foreach (var closed in new[] { timed, archived })
            {
                closed.Choices.First().action();
                Find.LetterStack.RemoveLetter(closed);
                Check(closed.answered && closed.faction == issuer &&
                    priorGift == (fs.treasury, Silver(), issuer.PlayerGoodwill, RulerAudience.StatAccepted), "H5 archived gift replay");
            }
            fs.treasury = 399;
            var one = Audience(issuer, AudienceProposal.Gift, 200);
            var two = Audience(issuer, AudienceProposal.Gift, 200);
            start = Silver();
            one.Choices.First().action();
            two.Choices.First().action();
            Find.LetterStack.RemoveLetter(two);
            Check(one.answered && fs.treasury == 199 && Silver() == start + 200, "H5 competing gifts overspent by one");
            fs.treasury = 0;
            Check(RulerAudience.GiftSilver(fs) == 0, "H5 promised unfunded gift");
            count++;

            Unanswered(comp, sides, Stance);
            count++;

            Lapsed(comp, map, fs);
            count++;

            SecondHost(comp, map, fs);
            count++;
        }
        finally
        {
            rig.UnpatchAll(rig.Id);
            issuers.Clear();
            issuer.defeated = false;
            foreach (var v in relations) { v.r.kind = v.kind; v.r.baseGoodwill = v.baseGoodwill; }
            (comp.warRequests, comp.revenge, fs.treasury, comp.lastWarRequestTick, comp.lastTributeTick, RulerAudience.StatAccepted) = old;
            truces(comp) = prior;
            comp.chronicle.Restore(history);
            foreach (var pod in map.listerThings.AllThings.OfType<Skyfaller>().Except(falling).ToArray()) pod.Destroy();
            restore();
        }
    }

    /// <summary>The goodwill a text announces ("goodwill about -6"); 0: none.</summary>
    private static int Announced(string text) =>
        Regex.Match(text, @"goodwill about ([+-]\d+)") is { Success: true } m ? int.Parse(m.Groups[1].Value) : 0;

    // Nobody answers: what it costs and which town it is about must be what the letter said.
    private static void Unanswered(LivingWorldComponent comp, FactionState[] sides, Action<Faction, int> stance)
    {
        Map colony = Neighbourhood.Home;
        var letters = Find.LetterStack.LettersListForReading;
        int now = Find.TickManager.TicksGame;
        var oldWars = comp.wars;
        float? oldRange = Demands.TestRange;
        FactionState changedAsker = null;
        RulerGoalKind oldGoal = RulerGoalKind.Hold;
        int oldGoalTarget = -1;
        FactionState selectedAsker = null;
        Settlement selectedHome = null;
        Faction selectedFoe = null;
        try
        {
            if (colony == null) { Check(false, "H6 no colony home"); return; }
            comp.warRequests.Clear();
            bool SelectPair()
            {
                float range = Demands.RangeFor(colony.Tile);
                foreach (FactionState a in sides)
                {
                    Faction af = a.faction;
                    if (af == null || af.defeated || af.IsPlayer || af.leader == null) continue;
                    foreach (CompSettlementLife h in a.settlements)
                    {
                        if (!h.Active || h.Settlement.Faction != af) continue;
                        foreach (FactionState e in sides)
                        {
                            Faction ef = e.faction;
                            if (ef == null || ef == af || ef.loadID == af.loadID || ef.IsPlayer || ef.defeated) continue;
                            foreach (CompSettlementLife t in e.settlements)
                            {
                                if (!t.Active || t.Settlement.Faction != ef || !SettlementOps.CanFall(t.Settlement)
                                    || Demands.Requested(comp, t.parent.ID)) continue;
                                float distance = Find.WorldGrid.ApproxDistanceInTiles(colony.Tile, t.Settlement.Tile);
                                if (!(distance < range)) continue;
                                selectedAsker = a;
                                selectedHome = h.Settlement;
                                selectedFoe = ef;
                                return true;
                            }
                        }
                    }
                }
                return false;
            }

            // Both production searches use the colony tile; the fixture makes the asker friendly and the foe hostile below.
            if (!SelectPair())
            {
                Demands.TestRange = float.MaxValue;
                SelectPair();
            }
            if (selectedAsker == null) { Check(false, "H6 no valid asker/home/enemy town pair"); return; }
            changedAsker = selectedAsker;
            oldGoal = changedAsker.goal;
            oldGoalTarget = changedAsker.goalTargetId;
            Faction f = selectedAsker.faction;
            Faction foe = selectedFoe;
            Settlement home = selectedHome;
            stance(foe, -100);
            foreach (var (goal, proposal) in new[] { (RulerGoalKind.Prosper, AudienceProposal.TradePact), (RulerGoalKind.Conquer, AudienceProposal.MarchWithUs) })
            {
                stance(f, 40);
                selectedAsker.goal = goal;
                selectedAsker.goalTargetId = foe.loadID;
                letters.Clear();
                RulerAudience.Open(f.leader, f, home);
                var letter = letters.OfType<ChoiceLetter_RulerAudience>().SingleOrDefault();
                if (letter?.proposal != proposal)
                {
                    Check(false, $"{proposal}: no such proposal here");
                    continue;
                }
                string text = letter.Text.Resolve().StripTags();
                var target = LivingWorldComponent.WorldObjectById(letter.targetId) as Settlement;
                Check(text.Contains(home.Label) && (proposal != AudienceProposal.MarchWithUs || target != null && text.Contains($"destroy {target.Label} within 30 days", StringComparison.OrdinalIgnoreCase)),
                    $"H6 {proposal} names another town: {text}");
                Check(text.Contains("No answer within 2 days counts as a refusal") && letter.disappearAtTick == now + 2 * GenDate.TicksPerDay,
                    $"H6 {proposal} deadline differs from its text: {text}");
                letter.objectors.Clear(); // no thoughts or deeds for the real colonists
                int announced = Announced(text);
                int after = f.PlayerGoodwill + f.CalculateAdjustedGoodwillChange(Faction.OfPlayer, announced);
                letter.disappearAtTick = now;
                Find.LetterStack.LetterStackUpdate();
                Check(announced < 0 && letter.answered && !letters.Contains(letter) && f.PlayerGoodwill == after && comp.warRequests.Count == 0,
                    $"H6 {proposal} unanswered: goodwill {f.PlayerGoodwill}, its text says {after}");
            }

            // TryWarRequest wants an asker friendly to the colony, at war with a faction owning a fallable town in reach: that is foe.
            stance(f, 40);
            comp.wars = new List<War> { new War { factionA = f.loadID, factionB = foe.loadID } };
            letters.Clear();
            AccessTools.Method(typeof(Demands), "TryWarRequest").Invoke(null, new object[] { comp, colony, now });
            if (comp.warRequests.Count == 0) { Check(false, "war request: no enemy town in range"); return; }
            var request = comp.warRequests.Single();
            string call = letters.OfType<ChoiceLetter>().Single().Text.Resolve().StripTags();
            Check(LivingWorldComponent.WorldObjectById(request.targetId) is Settlement asked && call.Contains($"defeat {asked.Label} within 30 days")
                && call.Contains($"{request.reward} silver") && request.deadlineTicks == now + 30 * GenDate.TicksPerDay, $"H6 war request differs from its text: {call}");
            int left = f.PlayerGoodwill;
            comp.lastWarRequestTick = comp.lastTributeTick = now;
            request.deadlineTicks = now - 1;
            Demands.DailyCheck(comp);
            Check(call.Contains("nothing is lost") && comp.warRequests.Count == 0 && f.PlayerGoodwill == left, $"H6 war request ran out: goodwill {f.PlayerGoodwill}, it was {left}: {call}");
        }
        finally
        {
            if (changedAsker != null)
            {
                changedAsker.goal = oldGoal;
                changedAsker.goalTargetId = oldGoalTarget;
            }
            comp.wars = oldWars;
            Demands.TestRange = oldRange;
        }
    }

    // A ruler received at the second home and gone again: that home gets the gift, and its people remember the answer.
    private static void SecondHost(LivingWorldComponent comp, Map first, FactionState fs)
    {
        var letters = Find.LetterStack.LettersListForReading;
        var (goal, treasury, deeds) = (fs.goal, fs.treasury, comp.deeds.ToList());
        bool ran = false;
        try
        {
            ran = CommissionChecks.WithSecondColony(first, second =>
            {
                Pawn colonist = (Pawn)GenSpawn.Spawn(TestPeople.New(PawnKindDefOf.Colonist, Faction.OfPlayer), second.Center, second);
                ChoiceLetter_RulerAudience Received()
                {
                    Pawn ruler = (Pawn)GenSpawn.Spawn(TestPeople.New(fs.faction.def.basicMemberKind ?? fs.faction.RandomPawnKind(), fs.faction), second.Center + IntVec3.East, second);
                    letters.Clear();
                    RulerAudience.Open(ruler, fs.faction, fs.settlements.First(t => t.Active).Settlement);
                    ruler.Destroy();
                    return letters.OfType<ChoiceLetter_RulerAudience>().Single();
                }
                try
                {
                    fs.goal = RulerGoalKind.Hold;
                    fs.treasury = 10000f;
                    int here = Demands.ColonySilver(second), home = Demands.ColonySilver(first);
                    var gift = Received();
                    Find.LetterStack.RemoveLetter(gift);
                    Check(gift.proposal == AudienceProposal.Gift && gift.giftSilver > 0 && Demands.ColonySilver(second) == here + gift.giftSilver && Demands.ColonySilver(first) == home,
                        $"H5 a gift of {gift.giftSilver} brought {Demands.ColonySilver(second) - here} to the home that received the ruler and {Demands.ColonySilver(first) - home} to the first one");
                    var march = Received();
                    march.proposal = AudienceProposal.MarchWithUs;
                    march.objectors.Add(colonist.thingIDNumber);
                    Find.LetterStack.RemoveLetter(march);
                    Check(colonist.needs.mood.thoughts.memories.GetFirstMemoryOfDef(LWThoughtDefOf.LW_StoodUpForHome) != null, "H5 the objector at the second home does not remember the refusal");
                }
                finally { colonist.Destroy(); }
                return true;
            });
        }
        finally
        {
            (fs.goal, fs.treasury) = (goal, treasury);
            comp.deeds.Clear();
            comp.deeds.AddRange(deeds);
        }
        Check(ran, "H5 no tile for a second home");
    }

    private static void Skip(string what) => Log.Warning($"[LivingWorld:test] auditH H7 SKIP {what}");

    // The remaining timed letters: each opened and run out through production code, then the real change is compared with the letter's numbers.
    private static void Lapsed(LivingWorldComponent comp, Map map, FactionState fs)
    {
        foreach (Action run in new Action[] { () => Plea(comp, map, fs), () => Order(comp, map, fs) })
        {
            try { run(); }
            catch (Exception e) { Log.Warning($"[LivingWorld:test] auditH H7 case threw: {e.Message}"); failures.Add("H7 case threw: " + e.Message); }
        }
    }

    /// <summary>H7a a visitor's plea left unanswered: the letter offers a favour for helping, and silence is not helping, so nothing moves.</summary>
    private static void Plea(LivingWorldComponent comp, Map map, FactionState fs)
    {
        var letters = Find.LetterStack.LettersListForReading;
        int goodwill = fs.faction.PlayerGoodwill;
        Pawn visitor = CommissionChecks.NewPawn(fs.faction);
        if (visitor == null) { Skip("plea: no visitor"); return; }
        GenSpawn.Spawn(visitor, CellFinder.RandomClosewalkCellNear(map.Center, map, 8), map);
        Lord lord = LordMaker.MakeNewLord(fs.faction, new LordJob_VisitColony(fs.faction, map.Center), map, new[] { visitor });
        bool always = VisitorPleas.TestAlways;
        try
        {
            VisitorPleas.TestAlways = true;
            VisitorPleas.TryPlea(comp, new IncidentContext
            {
                kind = ContextKind.Visit, factionId = fs.faction.loadID, originId = fs.settlements.First(t => t.Active).Settlement.ID,
                originName = fs.settlements.First(t => t.Active).Settlement.Label, story = (byte)HomeStory.War,
                createdTicks = Find.TickManager.TicksGame - 4 * GenDate.TicksPerHour,
            }, lord);
            ChoiceLetter_VisitorPlea plea = letters.OfType<ChoiceLetter_VisitorPlea>().LastOrDefault();
            if (plea == null) { Skip("plea: none offered"); return; }
            Check(plea.disappearAtTick > 0, "H7a plea set no deadline");
            plea.disappearAtTick = Find.TickManager.TicksGame;
            Find.LetterStack.LetterStackUpdate();
            Check(!letters.Contains(plea) && fs.faction.PlayerGoodwill == goodwill,
                $"H7a unanswered plea moved goodwill from {goodwill} to {fs.faction.PlayerGoodwill}");
        }
        finally
        {
            VisitorPleas.TestAlways = always;
            if (map.lordManager.lords.Contains(lord)) map.lordManager.RemoveLord(lord);
            if (visitor.Spawned) visitor.Destroy();
        }
    }

    /// <summary>H7b a purchase order left uncollected: its text says the goods go back to the town's stores, and that is what lapsing does.</summary>
    private static void Order(LivingWorldComponent comp, Map map, FactionState fs)
    {
        if (!PurchaseOrders.Active) { Skip("order: purchase orders off"); return; }
        CompSettlementLife life = fs.settlements.FirstOrDefault(t => t.Active);
        CommodityDef c = PurchaseOrders.Orderable.FirstOrDefault(d => d != null && life != null && d.index < life.stock.Length);
        if (c == null || life == null) { Skip("order: no stockable commodity"); return; }
        Pawn merchant = CommissionChecks.NewPawn(fs.faction);
        if (merchant == null) { Skip("order: no merchant"); return; }
        GenSpawn.Spawn(merchant, CellFinder.RandomClosewalkCellNear(map.Center, map, 8), map);
        Figure f = Figures.Register(merchant, FigureRole.Merchant, life.Settlement);
        if (f == null) { Skip("order: merchant not registered"); merchant.Destroy(); return; }
        Action undo = CommissionChecks.Relax(fs.faction);
        float stock = life.stock[c.index];
        try
        {
            life.stock[c.index] = 1e6f;
            PurchaseQuote q = PurchaseOrders.Quote(life, c, PurchaseOrders.TechOf(fs.faction));
            PurchaseOrder o = q.Ok ? PurchaseOrders.Place(f.id, c, q.price, map) : null;
            if (o == null) { Skip($"order: none placed ({q.refusal})"); return; }
            float before = life.stock[c.index]; // Place debited the goods
            o.expiresTick = Find.TickManager.TicksGame - 1;
            PurchaseOrders.DailyCheck(comp);
            Check(comp.purchaseOrders.All(x => x != o) && Math.Abs(life.stock[c.index] - (before + o.units)) < 0.2f, // single precision at a million
                $"H7b lapsed order: kept {comp.purchaseOrders.Count(x => x == o)}, stock {life.stock[c.index]} expected {before + o.units}");
        }
        finally
        {
            undo();
            life.stock[c.index] = stock;
            comp.figures.Remove(f);
            if (merchant.Spawned) merchant.Destroy();
        }
    }

    internal static int[] PodSilver(Map map, HashSet<Skyfaller> existing) =>
        map.listerThings.AllThings.OfType<Skyfaller>().Except(existing)
            .Select(p => ThingOwnerUtility.GetAllThingsRecursively(p).Where(t => t.def == ThingDefOf.Silver).Sum(t => t.stackCount))
            .OrderBy(n => n).ToArray();

    // Reference filter for the optimized exclusion mask. Outside the timed samples.
    private static int ReferenceCount(PlanetLayer surface, FactionDef def, Map home)
    {
        var occupied = Find.WorldObjects.AllWorldObjects.Select(o => o.Tile).ToHashSet();
        var adjacent = new List<PlanetTile>();
        foreach (var town in Find.WorldObjects.SettlementBases)
        {
            if (town.Tile.Layer != surface) continue;
            surface.GetTileNeighbors(town.Tile, adjacent);
            occupied.UnionWith(adjacent);
        }
        int count = 0;
        foreach (Tile tile in surface.Tiles)
        {
            var biome = tile.PrimaryBiome;
            if (tile.hilliness == Hilliness.Impassable || !biome.canBuildBase || !biome.implemented ||
                biome.settlementSelectionWeight <= 0f || occupied.Contains(tile.tile)) continue;
            if (home != null && Find.WorldGrid.ApproxDistanceInTiles(tile.tile, home.Tile) <= 12f) continue;
            if (!Territory.CanFound(null, tile.tile)) continue;
            float minimum = tile.MinTemperature;
            if (Renewal.MinimumTemperature(surface, tile) != minimum)
            {
                failures.Add($"H2 winter sample differed from vanilla at {tile.tile}");
                return -1;
            }
            if (def.minSettlementTemperatureChanceCurve.Evaluate(minimum) > 0) count++;
        }
        return count;
    }

    private static void Bench()
    {
        var world = Find.WorldGrid.Surface;
        var curveDef = DefDatabase<FactionDef>.GetNamedSilentFail("NudistTribe");
        if (curveDef?.minSettlementTemperatureChanceCurve == null)
        {
            failures.Add("H2 SKIP no NudistTribe temperature curve");
            return;
        }
        var cached = AccessTools.FieldRefAccess<Tile, float?>("cachedMinTemp");
        var temps = world.Tiles.Select(t => cached(t)).ToArray();
        var hills = Enumerable.Range(0, world.TilesCount).Select(i => world[i].hilliness).ToArray();
        var clock = SimClock.Save();
        var previousCount = Renewal.LastCandidateCount;
        var old = (Territory.StatChecks, Territory.StatRejected);
        int validations = 0;
        bool Validate(PlanetTile t)
        {
            validations++;
            return TileFinder.IsValidTileForNewSettlement(t);
        }
        try
        {
            foreach (Tile tile in world.Tiles) cached(tile) = null;
            long startBytes = GC.GetAllocatedBytesForCurrentThread();
            var cold = Stopwatch.StartNew();
            var coldSite = Renewal.SearchSites(curveDef, null, Validate);
            cold.Stop();
            long coldBytes = GC.GetAllocatedBytesForCurrentThread() - startBytes;
            Log.Message($"[LivingWorld:test] auditH cold {curveDef.defName} ms={cold.Elapsed.TotalMilliseconds:F3} bytes={coldBytes} site={coldSite} candidates={Renewal.LastCandidateCount}");
            Check(coldSite.Valid && cold.Elapsed.TotalMilliseconds <= 50, "H2 cold curve above 50ms or failed");
            foreach (bool empty in new[] { false, true })
            {
                if (empty)
                    for (int i = 0; i < hills.Length; i++) world[i].hilliness = Hilliness.Impassable;
                foreach (bool history in new[] { true, false })
                {
                    SimClock.Restore(new SimClock.State(history, history ? -GenDate.TicksPerYear : 0));
                    var home = history ? null : Neighbourhood.Home;
                    int reference = empty ? 0 : ReferenceCount(world, curveDef, home);
                    var ms = new double[30];
                    var bytes = new long[30];
                    int successes = 0, calls = 0, candidates = 0, visited = 0;
                    for (int i = -3; i < 30; i++)
                    {
                        validations = 0;
                        long allocated = GC.GetAllocatedBytesForCurrentThread();
                        long start = Stopwatch.GetTimestamp();
                        PlanetTile tile = Renewal.SearchSites(curveDef, home, Validate);
                        var elapsed = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                        if (i < 0) continue;
                        bytes[i] = GC.GetAllocatedBytesForCurrentThread() - allocated;
                        ms[i] = elapsed;
                        calls += validations;
                        candidates += Renewal.LastCandidateCount;
                        visited += world.TilesCount;
                        if (tile.Valid && world[tile].hilliness != Hilliness.Impassable) successes++;
                    }
                    Array.Sort(ms);
                    Array.Sort(bytes);
                    Log.Message($"[LivingWorld:test] auditH search=candidate history={history} empty={empty} " +
                        $"calls=30 surface={world.TilesCount} visited={visited} candidates={candidates} validations={calls} success={successes} " +
                        $"ms={0.5 * (ms[14] + ms[15]):F3}/{ms[28]:F3}/{ms[29]:F3} bytes={(bytes[14] + bytes[15]) / 2}/{bytes[28]}/{bytes[29]}");
                    Check(candidates == 30 * reference, $"H2 candidates {candidates} vs {30 * reference} from full filter");
                    Check(successes == (empty ? 0 : 30) && (empty ? calls == 0 : calls >= 30),
                        $"H2 unexpected successes={successes} validations={calls}");
                    Check(ms[28] <= 50, $"H2 search over budget, p95 {ms[28]:F3} ms");
                    count++;
                }
            }
        }
        finally
        {
            Renewal.LastCandidateCount = previousCount;
            SimClock.Restore(clock);
            (Territory.StatChecks, Territory.StatRejected) = old;
            for (int i = 0; i < hills.Length; i++) { world[i].hilliness = hills[i]; cached(world[i]) = temps[i]; }
        }
    }
}
