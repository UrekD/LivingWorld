using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Xml.Linq;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;
using Stopwatch = System.Diagnostics.Stopwatch;

namespace LivingWorld.Testing
{
    internal static class SplitChecks
    {
        private static bool Census => AutoTest.Plan == "life" && Environment.GetEnvironmentVariable("LIVINGWORLD_SPLITS_CENSUS") == "1";
        internal static bool Isolated => Census || AutoTest.Plan is "splits" or "splits-legacy" or "splits-removal";
        private static LivingWorldComponent C => LivingWorldComponent.Instance;
        private static LivingWorldSettings Settings => LivingWorldMod.Stored;
        private static readonly List<string> errors = new();
        private static readonly Harmony hooks = new("LivingWorld.Testing.Splits");
        private static void Report(string line) => Log.Message("[LivingWorld:splits] " + line);
        private static void Check(bool ok, string detail)
        {
            if (!ok && !errors.Contains(detail)) errors.Add(detail);
        }

        internal static void Register()
        {
            if (Census || AutoTest.Plan == "history-long") Observe();
            if (AutoTest.Plan == "agencycore")
            {
                AutoTest.Hourly.Add(Clients);
                AutoTest.Checks.Add(() => { Check(held.Count > 0 && released.Count > 0, "S8 client controls missing"); return errors; });
            }
            if (AutoTest.Plan == "splits") AutoTest.BeforeSave.Insert(0, () => Case("S1/S7", Stage));
            if (AutoTest.Plan == "splits")
            {
                AutoTest.OnBegin.Add(() => Case("S11", B01Legacy));
                AutoTest.AfterReload.Add(() => Case("S11 reload", B01LegacyReload));
            }
            if (AutoTest.Plan == "splits-legacy") AutoTest.OnBegin.Add(() => Case("S9", Legacy));
            if (AutoTest.Plan is "splits" or "splits-legacy")
            {
                AutoTest.BeforeSave.Insert(AutoTest.Plan == "splits" ? 1 : 0, () => Case("S7 writes", Alter));
                AutoTest.AfterReload.Add(() => Case("S7 reload", Reload));
            }
            // The cull must run before the common snapshot: WorldChecks registers its snapshot first, so a cull at the end would snapshot
            // entries the round trip must not see.
            if (AutoTest.Plan == "splits") AutoTest.BeforeSave.Insert(2, CullLegacy);
            if (AutoTest.Plan.StartsWith("splits")) AutoTest.Checks.Add(Controlled);
        }

        private static void Hook(Type type, string method, string before = null, string after = null, Type[] parameters = null)
        {
            HarmonyMethod Handler(string name) => name == null ? null : new HarmonyMethod(typeof(SplitChecks), name);
            hooks.Patch(AccessTools.Method(type, method, parameters), Handler(before), Handler(after));
        }

        // Hold only scalar IDs across the menu reload. No simulated choices, searches or draws in these hooks.
        private sealed class Exposure
        {
            public int days, eligible, senders, attempts, parties, instant, founded;
            public override string ToString() => $"days={days} eligible={eligible} senders={senders} attempts={attempts} parties={parties} instant={instant} founded={founded}";
        }
        private static readonly Dictionary<(int id, bool history), Exposure> counts = new();
        private static readonly HashSet<int> born = new(), dead = new(), launched = new();
        private static readonly Dictionary<(bool history, bool search), List<(double total, double expansion)>> samples = new();
        private static bool observing, expanding, arriving, searched;
        private static int scripted, hours, liberations, arrivals, clients;
        private static double expandMs;
        private static string Phase => SimClock.InHistory ? "history" : "live";
        private static Exposure For(int id)
        {
            var key = (id, SimClock.InHistory);
            if (!counts.TryGetValue(key, out Exposure value)) counts[key] = value = new();
            return value;
        }

        private static void Observe()
        {
            observing = true; // On some native boots the first game ticks run before OnBegin.
            Hook(typeof(Rebellion), "Rise", nameof(BeforeRise), nameof(AfterRise));
            Hook(typeof(Rebellion), "Liberate", after: nameof(Liberated));
            Hook(typeof(Renewal), "Arrive", after: nameof(Renewed));
            Hook(typeof(Tributaries), "MakeClient", after: nameof(Client));
            Hook(typeof(WorldHistory), "Generate", after: nameof(Landed));
            Hook(typeof(Expansion), "DailyStep", nameof(Enter), nameof(Leave));
            Hook(typeof(Expansion), nameof(Expansion.Settle), after: nameof(Settled), parameters: new[]
                { typeof(LivingWorldComponent), typeof(Faction), typeof(Settlement), typeof(PlanetTile), typeof(float), typeof(string) });
            Hook(typeof(PartyWorker_Settlers), "ArrivedAtDestination", nameof(Returning), nameof(Arrived));
            Hook(typeof(LivingWorldComponent), "DailyStep", after: nameof(Measured));
            Hook(typeof(Expansion), Search == null ? "TryFindSite" : "TryFindAutonomousSite", nameof(Attempt));
            if (Census)
            {
                foreach (string name in new[] { "Hourly", "FireAgain", "InviteHourly", "InviteLife" })
                    Hook(typeof(BridgeChecks), name, nameof(Scripted));
                AutoTest.Hourly.Add(() =>
                {
                    hours++;
                    if (Find.AnyPlayerHomeMap is Map map)
                        foreach (Pawn p in map.mapPawns.FreeColonistsSpawned)
                            Check(!(p.needs?.food?.CurLevelPercentage < 0.999f || p.needs?.mood?.CurLevel < 0.699f), "hourly upkeep");
                });
            }
            AutoTest.OnBegin.Add(() =>
            {
                observing = true;
                var info = Find.World.info;
                Report($"seed={info.seedString} coverage={info.planetCoverage} difficulty={Find.Storyteller.def.defName}/{Find.Storyteller.difficultyDef.defName} traffic={Settings.worldTraffic} visitors={Settings.npcVisitors} history={Settings.historyYears} friendlyStart={Census}");
                if (Census) Check(info.seedString == Environment.GetEnvironmentVariable("LIVINGWORLD_SEED") && info.planetCoverage == 0.3f
                    && Find.Storyteller.def == StorytellerDefOf.Cassandra && Find.Storyteller.difficultyDef.defName == "Peaceful"
                    && Settings.historyYears == 2 && Settings.worldTraffic == WorldTraffic.Busy && Settings.npcVisitors && AutoTest.Days == 60
                    && !AutoTest.Hourly.Any(a => a.Method.Name is "Hourly" or "InviteHourly" && a.Method.DeclaringType == typeof(BridgeChecks)), "census setup");
            });
            string snapshot = null;
            string Snapshot() => string.Join(",", WorldParty.All
                .Where(p => p.kind == LWPartyDefOf.LW_Settlers && p.phase == PartyPhase.Outbound)
                .OrderBy(p => p.ID).Select(p => $"{p.ID}/{p.Faction.loadID}/{p.originId}/{p.destinationTile}"));
            AutoTest.BeforeSave.Add(() => { snapshot = Snapshot(); Report("half " + snapshot); });
            AutoTest.AfterReload.Add(() =>
            {
                Check(snapshot == Snapshot() && born.All(id => C.FactionById(id) != null), "census reload");
                Report("reloaded " + Snapshot());
            });
            AutoTest.Checks.Insert(0, FinishObservation);
        }

        private static void Scripted() { if (observing) scripted++; }
        private static void BeforeRise(out int __state) => __state = C.rebellions;
        private static void AfterRise(CompSettlementLife s, Faction parent, Faction fallen, string claimantHouse, string cause, int __state)
        {
            if (!observing || C.rebellions == __state) return;
            int id = s.Settlement.Faction.loadID;
            Check(C.rebellions == __state + 1 && id != parent.loadID && born.Add(id), "birth identity");
            string branch = fallen != null ? "restored" : claimantHouse != null ? "house" : cause == null ? "unrest"
                : cause == "LW_WarCause_OldWays".Translate().Resolve() ? "oldways" : "succession";
            Report($"{Phase} birth={id} branch={branch} tick={SimClock.Now} event={C.wars.Last(w => w.Between(id, parent.loadID)).chronicleId}");
        }
        private static void Liberated() { if (observing) { liberations++; Report(Phase + " liberation"); } }
        private static void Renewed(Faction __result) { if (observing && __result != null) { arrivals++; Report($"{Phase} renewal={__result.loadID}"); } }
        private static void Client(Faction __result) { if (observing && __result != null) { clients++; Report($"{Phase} client={__result.loadID}"); } }
        private static void Landed() => Report("landing=" + string.Join(",", born.Where(id => C.FactionById(id) is { defeated: false })));
        private static void Enter(out long __state)
        {
            __state = 0;
            if (!observing) return;
            expanding = true;
            foreach (FactionState fs in C.factionStates)
            {
                if (!born.Contains(fs.factionId) || fs.faction == null || fs.faction.defeated) continue;
                Exposure e = For(fs.factionId);
                e.days++;
                if (!Settings.allowExpansion || fs.settlements.Count == 0 || fs.treasury < 600 || Tributaries.IsClient(fs.faction)
                    || fs.settlements.Count >= Expansion.Cap(C, fs) || PartyBudget.CountOf(LWPartyDefOf.LW_Settlers, fs.faction) > 0) continue;
                e.eligible++;
                if (fs.settlements.Any(s => s.population > s.populationCapacity * 0.45f && s.prosperity > 0.38f && s.famineDays == 0)) e.senders++;
            }
            __state = Stopwatch.GetTimestamp();
        }
        private static void Attempt(object __0)
        {
            if (!expanding) return;
            int id = __0 is Faction f ? f.loadID : ((FactionState)__0).factionId;
            if (!born.Contains(id)) return;
            searched = true;
            For(id).attempts++;
        }
        private static void Leave(long __state)
        {
            if (!observing) return;
            expandMs = Stopwatch.GetElapsedTime(__state).TotalMilliseconds;
            expanding = false;
            foreach (WorldParty p in WorldParty.All)
                if (p.kind == LWPartyDefOf.LW_Settlers && p.phase == PartyPhase.Outbound && launched.Add(p.ID) && born.Contains(p.Faction.loadID))
                    For(p.Faction.loadID).parties++;
        }
        private static void Returning(WorldParty p) => arriving = observing && launched.Contains(p.ID);
        private static void Arrived() => arriving = false;
        private static void Settled(Faction f, Settlement origin, PlanetTile site, Settlement __result)
        {
            if ((!arriving && !expanding) || !born.Contains(f.loadID)) return;
            Exposure e = For(f.loadID);
            if (expanding) e.instant++;
            if (__result != null) e.founded++;
            Report($"{Phase} settle={f.loadID} distance={(origin == null ? -1 : Find.WorldGrid.ApproxDistanceInTiles(origin.Tile, site)):F2} success={__result != null}");
        }
        private static void Measured()
        {
            if (!observing) return;
            var key = (SimClock.InHistory, searched);
            if (!samples.TryGetValue(key, out var list)) samples[key] = list = new();
            list.Add((C.lastDailyMs, expandMs));
            searched = false;
            foreach (int id in born)
                if (C.FactionById(id)?.defeated == true && dead.Add(id)) Report($"{Phase} death={id}");
        }
        private static string Stats(IEnumerable<double> values)
        {
            double[] v = values.Order().ToArray();
            return $"n={v.Length} median={v[(v.Length-1)/2]:F4} p95={v[(int)Math.Ceiling(v.Length*0.95)-1]:F4} max={v.Last():F4} slow={v.Count(x => x > 40)}";
        }
        private static IEnumerable<string> FinishObservation()
        {
            observing = false;
            Check(scripted == 0 && (!Census || hours >= 1440), "scripted calls or missing upkeep");
            foreach (var (key, value) in counts) Report($"history={key.history} child={key.id} policy={Policy?.GetValue(C.factionStates.FirstOrDefault(x => x.factionId == key.id))} {value}");
            foreach (var (key, v) in samples) Report($"history={key.history} search={key.search} daily {Stats(v.Select(x => x.total))} expand {Stats(v.Select(x => x.expansion))}");
            Report($"births={born.Count} deaths={dead.Count} liberations={liberations} renewals={arrivals} clients={clients} scripted={scripted} hours={hours} visits={Bridge.StatVisitsArrived} trades={Bridge.StatTradesArrived} raids={Bridge.StatRaidsArrived} survivors={Find.AnyPlayerHomeMap?.mapPawns.FreeColonistsSpawnedCount ?? 0}");
            return errors;
        }

        private const BindingFlags Internal = BindingFlags.Static | BindingFlags.NonPublic;
        private static readonly FieldInfo Policy = typeof(FactionState).GetField("splitDisposition", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly MethodInfo Search = typeof(Expansion).GetMethod("TryFindAutonomousSite", Internal);
        private static readonly FieldInfo Anchor = typeof(FactionState).GetField("splitOriginTile", BindingFlags.Instance | BindingFlags.NonPublic);
        private static readonly Type Feature = typeof(FactionState).Assembly.GetType("LivingWorld.SplitFactions");
        private static readonly MethodInfo Line = typeof(Page_Factions).GetMethod("SplitDispositionLine", Internal);
        private static readonly HashSet<int> held = new(), released = new();
        private static void Clients()
        {
            foreach (var r in C.tributaries)
                if (r.state is TributaryState.Held or TributaryState.Released && (r.state == TributaryState.Held ? held : released).Add(r.clientFactionId))
                {
                    Faction f = C.FactionById(r.clientFactionId);
                    Check(f != null && f.color == null && Mode(C.ExistingStateFor(f)) == 0, $"S8 client {r.state} {r.clientFactionId}");
                    Report($"S8 client {r.state} {r.clientFactionId}");
                }
        }
        private static int Mode(FactionState fs) => Policy == null || fs == null ? -1 : Convert.ToInt32(Policy.GetValue(fs));
        private static PlanetTile Origin(FactionState fs) => (PlanetTile?)Anchor?.GetValue(fs) ?? PlanetTile.Invalid;
        private static void Assign(FactionState fs, int mode, PlanetTile origin)
        {
            Policy?.SetValue(fs, Enum.ToObject(Policy.FieldType, mode));
            Anchor?.SetValue(fs, origin);
        }
        private static (uint, uint, int) RandomState() =>
            ((uint)AccessTools.Field(typeof(Rand), "seed").GetValue(null), (uint)AccessTools.Field(typeof(Rand), "iterations").GetValue(null),
             ((System.Collections.ICollection)AccessTools.Field(typeof(Rand), "stateStack").GetValue(null)).Count);

        private static void Require(bool ok, string detail)
        {
            if (!ok) throw new InvalidOperationException(detail);
        }
        private static void Case(string name, Action run)
        {
            int before = errors.Count;
            Rand.PushState(72341);
            try { run(); }
            catch (Exception ex) { errors.Add(name + " " + ex.GetBaseException().Message); Report(name + " " + ex); }
            finally { Rand.PopState(); }
            Report((before == errors.Count ? "PASS " : "FAIL ") + name + " " + string.Join(", ", errors.Skip(before)));
        }
        private static IEnumerable<string> Controlled()
        {
            if (AutoTest.Plan == "splits-legacy") Case("S9 variants", MigrationCases);
            if (AutoTest.Plan == "splits-removal") Case("S10", Removal);
            if (AutoTest.Plan == "splits")
            {
                foreach (string branch in new[] { "S2", "S3a", "S3b", "S4" })
                    Case(branch, () => Birth(Realm(branch == "S2" ? 5 : branch == "S4" ? 3 : 6), branch));
                Case("S5", Sites);
                Case("S6a", Rolls);
                Case("S6b", Senders);
                Case("S7 loss", Loss);
                Case("S8", Controls);
                Case("performance", Benchmark);
                Case("S6c", Gates);
                Case("S6d", Draws);
            }
            return errors;
        }

        private static void Reindex()
        {
            C.RebuildIndexes(true);
            Territory.Rebuild(C);
        }
        private static bool Vacant(PlanetTile t) => !Find.WorldObjects.AnyWorldObjectAt(t) && !Find.WorldObjects.AnySettlementBaseAtOrAdjacent(t)
            && TileFinder.IsValidTileForNewSettlement(t);
        private static float Distance(PlanetTile a, PlanetTile b) => Find.WorldGrid.ApproxDistanceInTiles(a, b);
        private static Dictionary<PlanetTile, int> Flood(PlanetTile start, int steps)
        {
            var queue = new Queue<PlanetTile>();
            var result = new Dictionary<PlanetTile, int> { [start] = 0 };
            var neighbors = new List<PlanetTile>();
            queue.Enqueue(start);
            while (queue.TryDequeue(out var t))
            {
                if (result[t] == steps) continue;
                t.Layer.GetTileNeighbors(t, neighbors);
                foreach (var n in neighbors)
                    if (!result.ContainsKey(n) && !n.Tile.PrimaryBiome.impassable && n.Tile.hilliness != Hilliness.Impassable)
                    {
                        result[n] = result[t] + 1;
                        queue.Enqueue(n);
                    }
            }
            return result;
        }

        // Real vanilla settlements, separate from the subjects of the shared end checks.
        private static FactionState Realm(int size)
        {
            Reindex();
            FactionDef def = C.livingStates.Select(x => x.faction.def).First(d => Rebellion.CanSplit(d) && !d.permanentEnemy && d.techLevel == TechLevel.Industrial);
            Faction f = Rebellion.CreateFaction(def);
            int left = size;
            foreach (var t in Flood(Neighbourhood.Home.Tile, 50).Keys)
            {
                if (Distance(t, Neighbourhood.Home.Tile) < 14 || !Vacant(t) || !Territory.CanFound(f, t)) continue;
                SettlementOps.Found(f, t, left == size ? 300 : 180);
                if (--left == 0) break;
            }
            Reindex();
            var fs = C.StateFor(f);
            Require(left == 0 && fs.settlements.Count == size, "SKIP no legal realm");
            Rulers.InitNewFaction(C, f);
            return fs;
        }

        private static int Seed(float lower, float upper, bool restoration = false)
        {
            for (int seed = 1; seed < 100000; seed++)
            {
                Rand.PushState(seed);
                try
                {
                    float v = Rand.Value;
                    if (v > lower && v < upper && (!restoration || Rand.Value < Tuning.T.restoredRiseFactor)) return seed;
                }
                finally { Rand.PopState(); }
            }
            throw new InvalidOperationException("SKIP seed interval");
        }
        private static uint Mixed(int id)
        {
            uint word = unchecked((uint)id * 2654435769u);
            return word ^ (word >> 16);
        }
        private static readonly Color[] swatches = { new Color32(232,102,63,255), new Color32(74,157,244,255), new Color32(38,213,68,255),
            new Color32(239,185,59,255), new Color32(182,107,223,255), new Color32(104,213,225,255) };
        private static readonly Color[] spares = { new Color32(83,69,153,255), new Color32(131,153,23,255), new Color32(138,255,115,255),
            new Color32(191,29,137,255), new Color32(110,38,255,255), new Color32(255,115,162,255), new Color32(92,153,112,255), new Color32(255,255,115,255) };
        private static int Rgb(Color32 c) => (c.r << 16) | (c.g << 8) | c.b;
        private static float Gap(Color a, Color b) => Rgb(a) == Rgb(b) ? 0 : new Vector3(a.r-b.r, a.g-b.g, a.b-b.b).sqrMagnitude;
        private static Color Expected(Faction child, Faction parent, Faction fallen, IEnumerable<Faction> references,
            Func<Faction, Color> tint = null)
        {
            tint ??= f => f.Color;
            var others = references.Where(f => f != child && f != parent && f != fallen && !f.Hidden && !f.IsPlayer && !f.defeated).ToList();
            float Nearest(Color c) => others.Select(f => Gap(c, tint(f))).DefaultIfEmpty(float.MaxValue).Min();
            List<Color> Fit(Color[] from) => Enumerable.Range(0, from.Length).Select(i => from[(i + Mixed(child.loadID) % from.Length) % from.Length])
                .Where(c => Gap(c, tint(parent)) > .1225f && (fallen == null || Gap(c, tint(fallen)) > .1225f))
                .OrderByDescending(Nearest).ToList();
            var fit = Fit(swatches);
            if (Nearest(fit[0]) <= .2f * .2f) fit.AddRange(Fit(spares));
            return fit.OrderByDescending(Nearest).First();
        }

        private static FactionState Birth(FactionState realm, string branch, Faction founders = null)
        {
            int last = C.lastRebellionTick, n = C.rebellions;
            var queue = KnowHow.TestPendingSplits;
            bool force = KnowHow.TestForceSplit, conquest = Settings.allowConquest;
            Faction parent = realm.faction;
            C.lastRebellionTick = FactionState.Never;
            Settings.allowConquest = true;
            KnowHow.TestPendingSplits = new();
            KnowHow.TestForceSplit = false;
            Rand.PushState(175);
            try
            {
                if (branch == "S4")
                {
                    founders = Rebellion.CreateFaction(C.livingStates.Select(x => x.faction.def).First(d => Rebellion.CanSplit(d) && !d.permanentEnemy && d != parent.def));
                    founders.defeated = true;
                    Reindex();
                }
                Settlement capital = SettlementOps.CapitalOf(parent);
                var eligible = realm.settlements.Where(x => x.Settlement != capital && x.Active && SettlementOps.CanFall(x.Settlement)).ToArray();
                Require(eligible.Length == realm.settlements.Count - 1 && Rebellion.CanRise(C) && C.HasIds(20) && Rebellion.CanSplit(parent.def), "SKIP birth prerequisites");
                var target = eligible.OrderByDescending(x => Distance(capital.Tile, x.Settlement.Tile)).First();
                foreach (var s in eligible) { s.unrest = .999f; s.prosperity = .9f; }
                target.unrest = 1;
                target.prosperity = .1f;
                target.originalFactionId = (founders ?? parent).loadID;
                target.occupiedSinceTicks = founders == null ? -1 : SimClock.Now;
                Settlement town = target.Settlement;
                int id = town.ID;
                var mat = town.Material;
                _ = town.ExpandingIconColor;
                if (town.def.expandingShader != null) _ = town.ExpandingMaterial;
                string cause = "LW_WarCause_Rebellion".Translate().Resolve();
                if (branch == "S2")
                {
                    Require(KnowHow.CanLearn(realm), "SKIP cannot advance");
                    KnowHow.TestAdvance(C, realm);
                    Require(KnowHow.TestPendingSplits.SequenceEqual(new[] { parent.loadID }), "advance queue");
                    KnowHow.TestForceSplit = true;
                    KnowHow.ProcessSplits(C);
                    Check(KnowHow.TestPendingSplits.Count == 0, "S2 queue");
                    cause = "LW_WarCause_OldWays".Translate().Resolve();
                }
                else if (branch is "S3a" or "S3b")
                {
                    int old = parent.leader.thingIDNumber;
                    parent.leader = null;
                    Require(parent.TryGenerateNewLeader() && parent.leader.thingIDNumber != old, "SKIP leader replacement");
                    realm.lastLeaderThingId = realm.rulerThingId = old;
                    realm.houseLeaderId = parent.leader.thingIDNumber;
                    realm.pendingNewHouse = branch == "S3b";
                    realm.pendingOldHouse = "Erlen";
                    realm.pendingOldGenerations = 3;
                    cause = realm.pendingNewHouse ? "LW_WarCause_Usurper".Translate("Erlen", realm.house).Resolve() : "LW_WarCause_Succession".Translate().Resolve();
                    Narrative.FactionDay(realm);
                }
                else
                {
                    var all = C.activeSettlements.ToList();
                    Rand.PushState(Seed(0, .02f, branch == "S4"));
                    try
                    {
                        C.activeSettlements.Clear();
                        C.activeSettlements.Add(target);
                        Rebellion.DailyStep(C, 1);
                    }
                    finally
                    {
                        Rand.PopState();
                        C.activeSettlements.Clear();
                        C.activeSettlements.AddRange(all);
                    }
                }
                Reindex();
                Faction child = town.Faction;
                if (branch == "liberation")
                {
                    Require(child == founders && C.rebellions == n, "S8 liberation");
                    return C.StateFor(child);
                }
                Require(C.rebellions == n + 1 && child != parent && town.ID == id && child.def == (founders ?? parent).def, "wrong rise");
                FactionState fs = C.ExistingStateFor(child);
                var entry = C.chronicle.entries.Last(e => e.factionA == child.loadID && e.defName == (founders == null ? "LW_Rebellion" : "LW_FactionRestored"));
                Check(entry.factionB == parent.loadID && entry.worldObjectId == id && fs.settlements.Single() == target
                    && C.wars.Any(w => w.chronicleId == entry.id && w.cause == cause && w.Involves(child.loadID) && w.Involves(parent.loadID)), branch + " war link");
                if (branch == "S2") Check(KnowHow.Effective(child) == child.def.techLevel, "S2 tech");
                if (branch == "S3b") Check(child.leader?.Name is NameTriple { IsValid: true, Last: "Erlen" } && fs.houseGenerations == 4, "S3b claimant");
                Check(Mode(fs) == Mixed(child.loadID) % 3 + 1 && Origin(fs) == town.Tile, branch + " disposition and origin");
                var allFactions = Find.FactionManager.AllFactionsListForReading;
                var expected = Expected(child, parent, founders, allFactions);
                Check(child.color.HasValue && ((Color32)child.Color).Equals((Color32)expected), branch + " ranked contrast");
                if (branch.StartsWith("S1") && Feature != null)
                {
                    allFactions.Reverse();
                    try
                    {
                        Color32 reversed = (Color)Feature.GetMethod("ChooseColor", Internal).Invoke(null, new object[] { child, parent, founders });
                        Check(reversed.Equals((Color32)expected), branch + " reversed contrast");
                    }
                    finally { allFactions.Reverse(); }
                }
                if (town.def.expandingShader != null)
                    Check(AccessTools.Field(typeof(WorldObject), "expandingMaterial").GetValue(town) == null, branch + " expanding material");
                Check(mat != town.Material && ((Color32)town.Material.color).Equals((Color32)expected) && ((Color32)town.ExpandingIconColor).Equals((Color32)expected), branch + " icon tint");
                Report($"{branch} owner={child.loadID} town={town.ID} cause={cause} policy={Mode(fs)} origin={Origin(fs)} rgb={Rgb(child.Color):X6}");
                return fs;
            }
            finally
            {
                Rand.PopState();
                KnowHow.TestPendingSplits = queue;
                KnowHow.TestForceSplit = force;
                Settings.allowConquest = conquest;
                C.lastRebellionTick = last;
            }
        }

        internal static (FactionState parent, FactionState child) TourBirth()
        {
            var parent = Realm(6);
            var child = Birth(parent, "tour");
            Require(errors.Count == 0, string.Join(", ", errors));
            return (parent, child);
        }

        private record Proof(int Id, int Mode, PlanetTile Tile, Color32 Tint);
        private static Proof first, second;
        private static int firstTownId;
        private static PlanetTile firstTownTile;
        private static Proof Remember(FactionState fs) => new(fs.factionId, Mode(fs), Origin(fs), fs.faction.Color);
        private static bool BirthEvent(ChronicleEntry e, int id) => e.factionA == id && e.defName is "LW_Rebellion" or "LW_FactionRestored";
        private static bool Rise(LegendRecord r, int id) => r.factionA == id && r.kind == LegendKind.Rise && r.detail is "split" or "restored";
        private static XElement StateXml(XDocument doc, int id) => doc.Descendants("factionStates").Elements("li").Single(e => (int?)e.Element("factionId") == id);
        private static XElement FactionXml(XDocument doc, int id) => doc.Descendants("allFactions").Elements("li").Single(e => ((int?)e.Element("loadID") ?? 0) == id);
        private static XDocument Read(string name) => XDocument.Load(GenFilePaths.FilePathForSavedGame(name));
        private static void VerifyXml(XDocument doc, Proof p, bool stripped)
        {
            XElement fs = StateXml(doc, p.Id);
            Check(p.Mode > 0 && (string)fs.Element("lw_splitDisposition") == Enum.GetName(Policy.FieldType, Enum.ToObject(Policy.FieldType, p.Mode))
                && (string)fs.Element("lw_splitOriginTile") == p.Tile.ToString(), "S7 XML policy/tile " + p.Id);
            var color = FactionXml(doc, p.Id).Element("color");
            if (C.FactionById(p.Id).color.HasValue)
                Check(color != null && ((Color32)ParseHelper.FromString<Color>(color.Value)).Equals(p.Tint), "S7 XML tint " + p.Id);
            var markers = doc.Descendants("li").Where(e => (string)e.Element("fa") == p.Id.ToString()
                && ((string)e.Element("def") is "LW_Rebellion" or "LW_FactionRestored" ||
                    (string)e.Element("kind") == "Rise" && (string)e.Element("detail") is "split" or "restored")).ToList();
            Check(stripped ? markers.Count == 0 : markers.Count > 0, "S7 XML markers " + p.Id);
        }
        private static void Stage()
        {
            using var history = SimClock.History(-1);
            var realm = Realm(6);
            Require(swatches.Concat(spares).Count(c => Gap(c, realm.faction.Color) > .1225f
                && !Find.FactionManager.AllFactionsVisible.Any(f => !f.defeated && Rgb(f.Color) == Rgb(c))) >= 2, "SKIP palette");
            first = Remember(Birth(realm, "S1a"));
            var town = C.StateFor(C.FactionById(first.Id)).settlements.Single().Settlement;
            (firstTownId, firstTownTile) = (town.ID, town.Tile);
            second = Remember(Birth(realm, "S1b"));
            Check(first.Id != second.Id && Rgb(first.Tint) != Rgb(second.Tint), "S1 sibling RGB");
            SaveClean("LW-split-clean");
        }
        private static void SaveClean(string name)
        {
            GameDataSaveLoader.SaveGame(name);
            var doc = Read(name);
            VerifyXml(doc, first, false);
            VerifyXml(doc, second, false);
        }
        private static void Alter()
        {
            Require(first != null && second != null, "birth setup incomplete");
            int removed = C.chronicle.entries.RemoveAll(e => BirthEvent(e, first.Id)) + C.legends.RemoveAll(r => Rise(r, first.Id));
            Require(removed > 0, "no markers removed");
            var other = C.StateFor(C.FactionById(second.Id));
            PlanetTile tile = Neighbourhood.Home.Tile;
            Require(tile != second.Tile, "no conflicting tile");
            Assign(other, (int)(Mixed(other.factionId) % 3 + 1) % 3 + 1, tile);
            second = Remember(other);
            Check(second.Tile == tile && second.Mode != Mixed(second.Id) % 3 + 1, "S7 conflicting assignment");
        }
        private static void Reload()
        {
            Require(first != null && second != null, "birth setup incomplete");
            var doc = Read("LivingWorldAutotest");
            foreach (Proof p in new[] { first, second })
            {
                VerifyXml(doc, p, p == first);
                var fs = C.ExistingStateFor(C.FactionById(p.Id));
                Check(p.Mode > 0 && Remember(fs) == p, "S7 saved values " + p.Id);
                Check((C.chronicle.entries.Any(e => BirthEvent(e, p.Id)) || C.legends.Any(r => Rise(r, p.Id))) == (p == second), "S7 markers " + p.Id);
            }
        }
        // Replay the palette against the input colours in recovery order: reading f.Color here would let an erroneous override validate
        // itself.
        private static void LegacyColors(XDocument raw, XDocument upgraded)
        {
            var all = Find.FactionManager.AllFactionsListForReading;
            Color Input(Faction f)
            {
                var old = FactionXml(raw, f.loadID);
                if (old.Element("color") is { Value.Length: > 0 } value) return ParseHelper.FromString<Color>(value.Value);
                return f.def.colorSpectrum.NullOrEmpty() ? Color.white :
                    ColorsFromSpectrum.Get(f.def.colorSpectrum, (float?)old.Element("colorFromSpectrum") ?? 0f);
            }
            var colors = all.ToDictionary(f => f, Input);
            foreach (var fs in C.factionStates.Where(x => FactionState.IsSimulated(x.faction)).OrderBy(x => x.factionId))
            {
                var f = fs.faction;
                int id = f.loadID;
                var entry = C.chronicle.entries.Where(e => BirthEvent(e, id)).MinBy(e => e.id);
                var records = C.legends.Where(r => Rise(r, id)).ToList();
                var parents = records.Where(r => r.detail == "split").Select(r => r.factionB)
                    .Append(entry?.factionB ?? -1).Where(x => x >= 0).Distinct().ToList();
                var parent = parents.Count == 1 ? C.FactionById(parents[0]) : null;
                var fallen = C.FactionById(records.FirstOrDefault(r => r.detail == "restored")?.factionB ?? -1);
                var saved = FactionXml(upgraded, id).Element("color");
                if (parent != null && parent != f && parent != fallen && Gap(colors[f], colors[parent]) <= .1225f)
                {
                    colors[f] = Expected(f, parent, fallen, all, x => colors[x]);
                    Check(f.color.HasValue && saved != null && saved.Value.Length > 0 &&
                        ((Color32)ParseHelper.FromString<Color>(saved.Value)).Equals((Color32)colors[f]), "S9 corrected override " + id);
                }
                else Check(XNode.DeepEquals(FactionXml(raw, id).Element("color"), saved), "S9 preserved override " + id);
                Check(((Color32)f.Color).Equals((Color32)colors[f]), "S9 effective tint " + id);
            }
        }

        private static void Legacy()
        {
            var raw = Read(AutoTest.LoadSaveName);
            Require(!raw.Descendants("lw_splitDisposition").Any() && !raw.Descendants("lw_splitOriginTile").Any(), "not a legacy save");
            Reindex();
            var children = new List<FactionState>();
            int controls = 0;
            foreach (var fs in C.livingStates)
            {
                int id = fs.factionId;
                var entry = C.chronicle.entries.Where(e => BirthEvent(e, id)).MinBy(e => e.id);
                var record = C.legends.Where(r => Rise(r, id)).MinBy(r => r.id);
                var old = FactionXml(raw, id);
                if (entry == null && record == null)
                {
                    Check(Mode(fs) == 0, $"S9 ordinary {id}");
                    controls++;
                    continue;
                }
                PlanetTile tile = entry?.tile ?? new PlanetTile(record.tile, Find.WorldGrid.Surface);
                Report($"S9 id={id} event={entry?.id} legend={record?.id} tile={tile} old={old.Element("color")} spectrum={old.Element("colorFromSpectrum")} mode={Mode(fs)}");
                Check(Mode(fs) == Mixed(id) % 3 + 1 && Origin(fs) == tile, "S9 recovered " + id);
                if (tile.Valid) children.Add(fs);
            }
            Require(children.Count > 0 && controls > 0, "SKIP legacy requires an anchored child");
            // Compare the first paused upgrade before adding any extra fixtures.
            GameDataSaveLoader.SaveGame("LW-split-upgraded");
            var upgraded = Read("LW-split-upgraded");
            LegacyColors(raw, upgraded);
            foreach (var fs in children) VerifyXml(upgraded, Remember(fs), false);
            static IEnumerable<string> Owners(XDocument doc) => doc.Descendants("worldObjects").Descendants("li")
                .Where(e => (string)e.Attribute("Class") == "Settlement")
                .Select(e => $"{e.Element("ID")} {e.Element("faction")}").Order();
            Check(Owners(raw).Any() && Owners(raw).SequenceEqual(Owners(upgraded)), "S9 settlement owners changed");
            foreach (var fs in C.livingStates)
            {
                var old = FactionXml(raw, fs.factionId);
                var now = FactionXml(upgraded, fs.factionId);
                Check(XNode.DeepEquals(old.Element("relations"), now.Element("relations")), "S9 relations " + fs.factionId);
                Check((string)old.Element("colorFromSpectrum") == (string)now.Element("colorFromSpectrum"), "S9 spectrum");
            }
            if (children.Count == 1)
            {
                using var scope = SimClock.History(-1);
                children.Add(Birth(Realm(5), "S9 control"));
            }
            first = Remember(children[0]);
            second = Remember(children[1]);
        }
        private static void MigrationCases()
        {
            var subject = C.StateFor(C.FactionById(first.Id));
            var parent = C.livingStates.First(f => f != subject).faction;
            var fallen = C.livingStates.First(f => f != subject && f.faction != parent).faction;
            var f = subject.faction;
            C.chronicle.entries.RemoveAll(e => BirthEvent(e, first.Id));
            C.legends.RemoveAll(r => Rise(r, first.Id));
            var e = new ChronicleEntry { id = 1, defName = "LW_Rebellion", factionA = first.Id, factionB = parent.loadID, tile = first.Tile };
            var r = new LegendRecord { id = 1, kind = LegendKind.Rise, detail = "split", factionA = first.Id, factionB = parent.loadID, tile = 0 };
            string World() => string.Join(",", Find.WorldObjects.Settlements.Select(s => (s.ID, s.Faction?.loadID))) +
                string.Join(",", Find.FactionManager.AllFactionsListForReading.Where(x => x != f).Select(x => f.RelationWith(x, true)?.baseGoodwill));
            void Test(string name, bool chronicle, bool legend, Color initial, bool change, PlanetTile expected)
            {
                Assign(subject, 0, PlanetTile.Invalid);
                f.color = initial;
                if (chronicle) C.chronicle.entries.Add(e);
                if (legend) C.legends.Add(r);
                var before = RandomState();
                string world = World();
                Color32 expectedColor = change ? Expected(f, parent, legend && r.detail == "restored" ? fallen : null,
                    Find.FactionManager.AllFactions) : initial;
                Feature?.GetMethod("MigrateLegacy", Internal)?.Invoke(null, new object[] { C });
                Check(before == RandomState() && world == World() && Mode(subject) == (chronicle || legend ? 1 + Mixed(first.Id) % 3 : 0)
                    && Origin(subject) == expected && f.color.HasValue && ((Color32)f.Color).Equals(expectedColor), "S9 " + name);
                C.chronicle.entries.Remove(e);
                C.legends.Remove(r);
            }
            Test("absent", false, false, parent.Color, false, PlanetTile.Invalid);
            Test("chronicle", true, false, parent.Color, true, first.Tile);
            Test("legend", false, true, parent.Color, true, new PlanetTile(0));
            Test("far", true, true, Expected(f, parent, null, Array.Empty<Faction>()), false, first.Tile);
            e.tile = new PlanetTile(0, int.MaxValue);
            Test("invalid layer", true, true, parent.Color, true, new PlanetTile(0));
            r.tile = int.MaxValue;
            Test("out of bounds", true, true, parent.Color, true, PlanetTile.Invalid);
            e.factionB = int.MaxValue;
            Test("missing parent", true, false, parent.Color, false, PlanetTile.Invalid);
            e.factionB = parent.loadID;
            r.factionB = fallen.loadID;
            Test("contradiction", true, true, parent.Color, false, PlanetTile.Invalid);
            r.detail = "restored";
            e.defName = "LW_FactionRestored";
            Test("founders alone", false, true, fallen.Color, false, PlanetTile.Invalid);
            Test("restored", true, true, parent.Color, true, PlanetTile.Invalid);
            Check(Gap(f.Color, fallen.Color) > .1225f, "S9 fallen contrast");
            var duplicate = new LegendRecord { id = 2, kind = LegendKind.Rise, detail = "restored", factionA = first.Id,
                factionB = C.livingStates.First(x => x.faction != parent && x.faction != f && x.faction != fallen).factionId, tile = int.MaxValue };
            C.legends.Add(duplicate);
            Test("ambiguous founders", true, true, parent.Color, false, PlanetTile.Invalid);
            C.legends.Remove(duplicate);
            e.defName = "LW_Rebellion";
            e.factionB = -1;
            r.detail = "split";
            r.factionB = parent.loadID;
            var later = new ChronicleEntry { id = 2, defName = e.defName, factionA = first.Id, factionB = parent.loadID, tile = first.Tile };
            C.chronicle.entries.Add(later);
            Test("earliest missing parent", true, false, parent.Color, false, first.Tile);
            Test("legend substitutes", true, true, parent.Color, true, first.Tile);
            C.chronicle.entries.Remove(later);
        }

        private static PlanetTile Pick(FactionState fs, PlanetTile sender)
        {
            Require(Search != null, "missing autonomous search");
            object[] args = { fs, sender, PlanetTile.Invalid };
            var before = RandomState();
            bool found = (bool)Search.Invoke(null, args);
            PlanetTile site = (PlanetTile)args[2];
            Require(found == site.Valid && (found || site == PlanetTile.Invalid), "search result mismatch");
            if (Mode(fs) > 0) Require(before == RandomState(), "site search drew RNG");
            return site;
        }
        private static List<PlanetTile> Ranked(FactionState fs, PlanetTile sender, int mode, PlanetTile b, bool legal = true)
        {
            if (Territory.LayerOf(b) != Find.WorldGrid.Surface) b = sender;
            float radius = Distance(sender, b);
            var result = from t in Flood(sender, mode == 1 ? 16 : mode == 2 ? 24 : 20).Keys
                         let d = Distance(sender, t)
                         let r = Distance(b, t)
                         where mode == 1 ? d >= 3 && d <= 7 && r <= 8 : mode == 2 ? d >= 8 && d <= 16 : d >= 4 && d <= 12 && r >= radius + 4
                         where !legal || Vacant(t) && Territory.CanFound(fs.faction, t)
                         orderby mode == 1 ? r : mode == 2 ? -d : -r, t.tileId
                         select t;
            return result.ToList();
        }
        // Choose witnesses from a separate passable flood. The farther ruin from
        // the sender fails the outward rule, so using the sender as B picks it.
        private static void MigrantSites(FactionState fs, PlanetTile sender, PlanetTile birth, Action<PlanetTile> verify)
        {
            Require(birth.Valid && sender != birth, "SKIP coincident Migrant anchor");
            float limit = Distance(birth, sender) + 4;
            var sites = Ranked(fs, sender, 3, sender);
            var inward = sites.FirstOrDefault(t => Distance(birth, t) < limit, PlanetTile.Invalid);
            Require(inward.Valid, "SKIP no inward decoy");
            var outward = sites.Where(t => Distance(birth, t) >= limit && Distance(sender, t) < Distance(sender, inward))
                .OrderByDescending(t => Distance(birth, t)).ThenBy(t => t.tileId).ToList();
            Require(outward.Count >= 2, "SKIP no outward winners");
            var winner = outward[0];
            var alternate = outward.FirstOrDefault(t => Distance(sender, t) > Distance(sender, winner), PlanetTile.Invalid);
            var placed = new List<DestroyedSettlement>();
            try
            {
                foreach (var t in new[] { inward, winner, alternate }.Where(t => t.Valid))
                    placed.Add(Ruin(t, fs.faction));
                var legal = Flood(sender, 20).Keys.Where(t => Distance(sender, t) >= 4 && Distance(sender, t) <= 12
                    && Distance(birth, t) >= limit && Territory.CanFound(fs.faction, t))
                    .Select(t => (tile: t, ruin: Find.WorldObjects.DestroyedSettlementAt(t)))
                    .Where(x => x.ruin == null ? Vacant(x.tile) : !x.ruin.HasMap && Find.WorldReachability.CanReach(sender, x.tile)
                        && !Find.WorldObjects.AnySettlementBaseAtOrAdjacent(x.tile)
                        && !Find.WorldObjects.ObjectsAt(x.tile).Any(o => o is MapParent && o != x.ruin && !o.Destroyed))
                    .OrderByDescending(x => x.ruin != null).ThenByDescending(x => Distance(birth, x.tile)).ThenBy(x => x.tile.tileId)
                    .Select(x => x.tile).FirstOrDefault(PlanetTile.Invalid);
                Require(legal.Valid && legal == winner, "SKIP pre-existing higher ruin");
                Report($"Migrant birth={birth} sender={sender} decoy={inward} winner={winner}");
                verify(legal);
            }
            finally { foreach (var ruin in placed) if (ruin.Spawned) ruin.Destroy(); }
        }

        private static DestroyedSettlement Ruin(PlanetTile t, Faction f)
        {
            var ruin = (DestroyedSettlement)WorldObjectMaker.MakeWorldObject(t.LayerDef.DestroyedSettlementWorldObjectDef);
            ruin.Tile = t;
            ruin.SetFaction(f);
            Find.WorldObjects.Add(ruin);
            return ruin;
        }
        private static void Occupy(Faction f, IEnumerable<PlanetTile> band, Action test)
        {
            var snap = Territory.Current;
            int[] owners = snap.LiveOwners;
            int other = Array.FindIndex(snap.sources, s => s.faction != null && s.faction != f && s.obj.Spawned && !s.player);
            Require(other >= 0, "SKIP no foreign owner");
            var old = band.ToDictionary(t => t.tileId, t => owners[t.tileId]);
            try
            {
                foreach (int i in old.Keys) owners[i] = other + 1;
                test();
            }
            finally { foreach (var (i, slot) in old) owners[i] = slot; }
        }

        private static (FactionState fs, PlanetTile sender) Inland()
        {
            Reindex();
            foreach (var s in C.activeSettlements)
            {
                PlanetTile t = s.Settlement.Tile;
                if (Distance(t, Neighbourhood.Home.Tile) < 28) continue;
                var fs = C.ExistingStateFor(s.Settlement.Faction);
                if (fs == null || fs.faction.defeated || fs.faction.def.permanentEnemy || Flood(t, 24).Count < 970) continue;
                var sites = Ranked(fs, t, 2, t);
                if (sites.Count < 300 || Distance(t, sites[0]) < 15 || sites[0] != Ranked(fs, t, 2, t, false)[0]) continue;
                if (Find.WorldObjects.DestroyedSettlements.Any(r => Distance(t, r.Tile) < 17)) continue;
                return (fs, t);
            }
            throw new InvalidOperationException("SKIP no broad inland sender");
        }
        private static void Sites()
        {
            var (fs, sender) = Inland();
            var old = Remember(fs);
            try
            {
                foreach (int mode in new[] { 1, 2, 3 })
                {
                    Assign(fs, mode, sender);
                    var rank = Ranked(fs, sender, mode, sender);
                    Require(rank.Count > 3, "SKIP band empty");
                    Check(Pick(fs, sender) == rank[0], "S5 ranked vacancy " + mode);
                    if (mode == 2) Check(Distance(sender, rank[0]) >= 15, "S5 far edge");
                    var tie = rank.Skip(1).GroupBy(t => Distance(sender, t)).First(x => x.Count() >= 2).Take(2).ToArray();
                    var high = Ruin(tie[1], fs.faction);
                    var low = Ruin(tie[0], fs.faction);
                    var decoy = Ruin(Flood(sender, 24).Keys.First(t => Distance(sender,t) > 17 && Vacant(t)), fs.faction);
                    try
                    {
                        Check(Pick(fs, sender) == tie[0], "S5 ruin tie " + mode);
                        Occupy(fs.faction, new[] { tie[0] }, () => Check(Pick(fs, sender) == tie[1], "S5 foreign ruin"));
                        var stacked = SettlementOps.Found(fs.faction, tie[0], 100);
                        try { Check(Pick(fs, sender) != tie[0], "S5 occupied ruin"); }
                        finally { stacked.Destroy(); }
                        var blocker = SettlementOps.Found(fs.faction, Flood(tie[0], 1).Keys.First(t => t != tie[0] && Vacant(t)), 100);
                        try { Check(Pick(fs, sender) != tie[0], "S5 adjacency"); }
                        finally { blocker.Destroy(); }
                    }
                    finally { low.Destroy(); high.Destroy(); decoy.Destroy(); }
                    Assign(fs, mode, new PlanetTile(1, int.MaxValue));
                    Check(Pick(fs, sender) == rank[0] && !Pick(fs, new PlanetTile(0, int.MaxValue)).Valid, "S5 invalid layer");
                    Assign(fs, mode, PlanetTile.Invalid);
                    Check(Pick(fs, sender) == rank[0], "S5 sender fallback");
                    Occupy(fs.faction, Ranked(fs, sender, mode, sender, false), () => Check(!Pick(fs, sender).Valid, "S5 blocked " + mode));
                }
                PlanetTile birthplace = Ranked(fs, sender, 2, sender)[0];
                Assign(fs, 3, birthplace);
                MigrantSites(fs, sender, birthplace, winner => Check(Pick(fs, sender) == winner, "S5 outward from birthplace"));
                var outward = Ranked(fs, sender, 3, birthplace);
                Require(outward.Count > 1, "SKIP no outward vacancy");
                Check(Pick(fs, sender) == outward[0], "S5 outward vacancy");
                PlanetTile home = Neighbourhood.Home.Tile;
                int tier = Legends.Tier(Legends.Renown(C));
                var probe = Flood(home, tier + 2).First(k => k.Value == tier + 2 && Vacant(k.Key) && Territory.CanFound(fs.faction, k.Key)).Key;
                PlanetTile near = Flood(probe, 10).Keys.First(t => Distance(probe, t) >= 4 && Distance(probe, t) <= 6);
                Assign(fs, 1, probe);
                Require(Pick(fs, near) == probe, "SKIP renown winner unavailable");
                int length = C.chronicle.Count;
                try
                {
                    for (int i = 0; i < 60; i++) C.chronicle.entries.Add(new ChronicleEntry { def = LWChronicleDefOf.LW_Rebellion, involvesPlayer = true });
                    Check(Legends.Tier(Legends.Renown(C)) > tier && !Territory.CanFound(fs.faction, probe) && Pick(fs, near) != probe, "S5 live reach");
                }
                finally { C.chronicle.entries.RemoveRange(length, C.chronicle.Count - length); }
            }
            finally { Assign(fs, old.Mode, old.Tile); }
        }

        private static void Benchmark()
        {
            var (fs, t) = Inland();
            var old = Remember(fs);
            int length = C.chronicle.Count;
            var band = Ranked(fs, t, 2, t, false);
            var legal = Ranked(fs, t, 2, t);
            Require(Settings.borders && Neighbourhood.Home != null && legal.Count >= 300, "SKIP benchmark");
            var search = Search?.CreateDelegate<SearchSite>();
            Require(search != null, "missing benchmark search");
            const int shortlist = 64;
            void Run(bool blocked)
            {
                string scenario = blocked ? "blocked" : "open";
                var times = new List<double>(100);
                int calls = 0;
                for (int i = -10; i < 100; i++)
                {
            // Yield between searches on shared runners so a continuous burst doesn't exhaust the time slice.
                    System.Threading.Thread.Sleep(1);
                    int start = Territory.StatChecks;
                    long time = Stopwatch.GetTimestamp();
                    bool ok = search(fs, t, out PlanetTile found);
                    double ms = Stopwatch.GetElapsedTime(time).TotalMilliseconds;
                    calls = Territory.StatChecks - start;
                    Require(blocked ? !ok && found == PlanetTile.Invalid && calls == shortlist : ok && found == legal[0] && calls == 1,
                        $"{scenario} search result ok={ok} site={found} calls={calls}");
                    if (i >= 0) times.Add(ms);
                }
                Report($"blocked={blocked} sender={t} band={band.Count} legal={legal.Count} calls={calls} {Stats(times)} raw={string.Join(",", times)}");
                double p95 = times.Order().ElementAt(94);
                int budget = blocked ? 10 : 2;
                Check(p95 <= budget, $"{scenario} search p95={p95:F4} ms exceeds {budget} ms");
            }
            try
            {
                Assign(fs, 2, t);
                while (C.chronicle.Count < 4500) C.chronicle.entries.Add(new ChronicleEntry { def = LWChronicleDefOf.LW_Rebellion });
                Run(false);
                // Prove the full band is blocked outside the timer; the timed picker must validate only the shortlist.
                Occupy(fs.faction, band, () =>
                {
                    Require(legal.All(tile => !Territory.CanFound(fs.faction, tile)), "foreign band still open");
                    Run(true);
                });
                Require(legal.Any(tile => !band.Take(shortlist).Contains(tile)), "SKIP no legal site beyond shortlist");
                Occupy(fs.faction, band.Take(shortlist), () => Check(!Pick(fs, t).Valid, "searched beyond shortlist"));
            }
            finally
            {
                C.chronicle.entries.RemoveRange(length, C.chronicle.Count - length);
                Assign(fs, old.Mode, old.Tile);
            }
        }
        private delegate bool SearchSite(FactionState fs, PlanetTile near, out PlanetTile site);

        private static IEnumerable<WorldParty> Settlers(FactionState fs) =>
            WorldParty.All.Where(p => p.kind == LWPartyDefOf.LW_Settlers && p.Faction == fs.faction);

        private static void Isolate(FactionState fs, Action trial)
        {
            var funds = C.factionStates.ToDictionary(x => x, x => x.treasury);
            var towns = fs.settlements.ToDictionary(s => s, s => (s.population, s.prosperity, s.famineDays));
            var original = (fs.traits, fs.rulerTraits, fs.goal, Settings.worldParties, Settings.allowExpansion, Settings.simulateEconomy, Settings.maxParties);
            var frontier = (C.frontierEnabled, C.lw_frontierExpeditions);
            try
            {
                Require(!Settlers(fs).Any() && !Tributaries.IsClient(fs.faction) && fs.settlements.Count < Expansion.Cap(C, fs), "SKIP subject ineligible");
                foreach (var other in C.factionStates) other.treasury = 0;
                fs.treasury = 1000;
                fs.traits = new();
                fs.rulerTraits = new();
                fs.goal = RulerGoalKind.Hold;
                // Far settling (on in a new world) rolls once more after the ordinary roll these trials count (S6d has it on).
                (C.frontierEnabled, C.lw_frontierExpeditions) = (false, null);
                Settings.worldParties = Settings.allowExpansion = Settings.simulateEconomy = true;
                Settings.maxParties = Math.Max(Settings.maxParties, WorldParty.All.Count + 8);
                Require(PartyBudget.CanLaunchNpc(LWPartyDefOf.LW_Settlers), "SKIP no settler slot");
                foreach (var s in towns.Keys)
                {
                    s.population = Math.Max(200, s.populationCapacity);
                    s.prosperity = .9f;
                    s.famineDays = 0;
                }
                trial();
            }
            finally
            {
                (fs.traits, fs.rulerTraits, fs.goal, Settings.worldParties, Settings.allowExpansion, Settings.simulateEconomy, Settings.maxParties) = original;
                C.frontierEnabled = frontier.frontierEnabled;
                if (!C.preparedForRemoval) C.lw_frontierExpeditions = frontier.lw_frontierExpeditions; // S10's removal dropped the rows for good
                foreach (var (other, silver) in funds) other.treasury = silver;
                foreach (var (s, old) in towns) (s.population, s.prosperity, s.famineDays) = old;
                foreach (var p in Settlers(fs).ToArray()) p.Destroy();
            }
        }

        private static void Trial(FactionState fs, CompSettlementLife sender, int seed, bool launch, bool reject = false, bool roll = true,
            PlanetTile? expected = null)
        {
            var pops = fs.settlements.ToDictionary(s => s, s => s.population);
            float money = fs.treasury;
            float debit = Mathf.Max(Tuning.T.minPopulation, sender.population * .12f);
            var before = Find.WorldObjects.Settlements.ToHashSet();
            var existing = Settlers(fs).ToHashSet();
            bool travel = Settings.worldParties;
            string label = $"mode={Mode(fs)} travel={travel} seed={seed} goal={fs.goal} roll={roll}";
            if (expected.HasValue) Require(expected.Value.Valid, "invalid reference winner");
            // Replay from the same stack depth as the reference draw.
            (uint, uint, int) afterRoll;
            Rand.PushState(seed);
            try
            {
                if (roll) _ = Rand.Value;
                afterRoll = RandomState();
            }
            finally { Rand.PopState(); }
            Rand.PushState(seed);
            try
            {
                Expansion.DailyStep(C, 1);
                var added = Find.WorldObjects.Settlements.Where(s => !before.Contains(s)).ToList();
                var parties = Settlers(fs).Except(existing).ToList();
                if (!launch)
                {
                    Check(RandomState() == afterRoll, "unexpected RNG " + label);
                    Check(added.Count == 0 && parties.Count == 0 && fs.treasury == money
                        && pops.All(k => k.Key.population == k.Value), "unexpected roll or cost " + label);
                    return;
                }
                Check(fs.treasury == money - 500 && pops.All(k => k.Key.population == k.Value - (k.Key == sender ? debit : 0)), "debit " + label);
                Require(travel ? parties.Count == 1 && added.Count == 0 : parties.Count == 0 && added.Count == 1, "wrong dispatch " + label);
                if (travel)
                {
                    var p = parties.Single();
                    Check(p.originId == sender.Settlement.ID && p.population == debit && p.strength == debit
                        && (!expected.HasValue || expected.Value == p.destinationTile), "party payload " + label);
                    if (reject)
                    {
                        var blocked = SettlementOps.Found(fs.faction, p.destinationTile, 100);
                        p.Tile = p.destinationTile;
                        var worker = new PartyWorker_Settlers();
                        Check(!worker.ArrivedAtDestination(p) && p.phase == PartyPhase.Returning && blocked.Spawned, "S5 return");
                        p.Tile = sender.Settlement.Tile;
                        worker.ArrivedHome(p);
                        Check(Math.Abs(pops[sender] - sender.population) < .001f, "S5 restored population");
                    }
                }
                else Check(added[0].Faction == fs.faction && (!expected.HasValue || expected.Value == added[0].Tile), "instant site " + label);
            }
            finally
            {
                Rand.PopState();
                foreach (var p in Settlers(fs).Except(existing).ToArray()) p.Destroy();
                foreach (var st in Find.WorldObjects.Settlements.Where(s => !before.Contains(s)).ToArray()) st.Destroy();
                foreach (var (s, pop) in pops) s.population = pop;
                fs.treasury = money;
                Reindex();
            }
        }

        private static void Rolls()
        {
            var fs = Realm(1);
            Isolate(fs, () =>
            {
                var s = fs.settlements.Single();
                float cap = Expansion.Cap(C, fs);
                foreach (bool travel in new[] { true, false })
                foreach (bool expand in new[] { false, true })
                {
                    Settings.worldParties = travel;
                    fs.goal = expand ? RulerGoalKind.Expand : RulerGoalKind.Hold;
                    float[] cuts = { 0, .012f, .018f, .02f, .024f, .033f, .036f, .04f, .066f, 1 };
                    for (int i = 1; i < cuts.Length; i++)
                    {
                        int seed = Seed(cuts[i-1], cuts[i]);
                        for (int mode = 0; mode <= 3; mode++)
                        {
                            Assign(fs, mode, s.Settlement.Tile);
                            Check(Expansion.Cap(C, fs) == cap, "S6a cap");
                            float threshold = new[] { .02f, .012f, .033f, .018f }[mode] * (expand ? 2 : 1);
                            Trial(fs, s, seed, cuts[i] <= threshold, reject: travel && !expand && i == 1 && mode == 2);
                        }
                    }
                }
            });
        }
        private static void Senders()
        {
            var fs = Realm(1);
            var near = fs.settlements.Single();
            // Exact spherical ties depend on the generated land; try nearby birthplaces until both senders have a valid outward site.
            PlanetTile b = PlanetTile.Invalid, left = b, right = b, beyond = b;
            var land = Flood(near.Settlement.Tile, 40).Keys.Where(t => Vacant(t) && Territory.CanFound(fs.faction, t)).ToList();
            foreach (var candidate in Flood(near.Settlement.Tile, 7).Keys)
            {
                var pair = land.GroupBy(t => Distance(candidate, t)).FirstOrDefault(g => g.Key >= 8 && g.Key <= 24
                    && g.Count() >= 2 && Distance(g.First(), g.Last()) > 3
                    && Ranked(fs, g.First(), 3, candidate).Count > 0 && Ranked(fs, g.Last(), 3, candidate).Count > 0);
                if (pair == null) continue;
                beyond = land.FirstOrDefault(t => Distance(candidate, t) > pair.Key + 3, PlanetTile.Invalid);
                if (!beyond.Valid) continue;
                (b, left, right) = (candidate, pair.First(), pair.Last());
                break;
            }
            Require(b.Valid, "SKIP no exact outward sender pair");
            var far = SettlementOps.Found(fs.faction, left, 150).GetComponent<CompSettlementLife>();
            var other = SettlementOps.Found(fs.faction, right, 140).GetComponent<CompSettlementLife>();
            var sick = SettlementOps.Found(fs.faction, beyond, 160).GetComponent<CompSettlementLife>();
            float avg = C.initialAvgSettlements;
            C.initialAvgSettlements = 10;
            Reindex();
            try
            {
                Isolate(fs, () =>
                {
                    float population = fs.settlements.Max(x => x.population);
                    near.population = population + 50;
                    sick.population = population + 80;
                    sick.famineDays = 2;
                    far.population = population + 10;
                    other.population = population;
                    int seed = Seed(0, .012f);
                    Assign(fs, 3, b);
                    Require(Distance(b, far.Settlement.Tile) == Distance(b, other.Settlement.Tile)
                        && Ranked(fs, far.Settlement.Tile, 3, b).Count > 0, "SKIP no outward site");
                    void Dispatch(CompSettlementLife source) => MigrantSites(fs, source.Settlement.Tile, b,
                        winner => Trial(fs, source, seed, true, expected: winner));
                    Dispatch(far);
                    other.population += 20;
                    Dispatch(other);
                    other.population = far.population;
                    fs.settlements.Reverse();
                    Dispatch(far);
                    Settings.worldParties = false;
                    Dispatch(far);
                    Assign(fs, 3, PlanetTile.Invalid);
                    var fallback = Ranked(fs, near.Settlement.Tile, 3, PlanetTile.Invalid).FirstOrDefault(PlanetTile.Invalid);
                    Require(fallback.Valid, "SKIP no fallback destination");
                    foreach (bool travel in new[] { false, true })
                    {
                        Settings.worldParties = travel;
                        // A vacant site beyond the shortlist is insufficient: offer a legal ruin so both routes have a known top-ranked
                        // destination.
                        var ruin = Ruin(fallback, fs.faction);
                        try { Trial(fs, near, seed, true, expected: fallback); }
                        finally { if (ruin.Spawned) ruin.Destroy(); }
                    }
                });
            }
            finally { C.initialAvgSettlements = avg; }
        }

        private static int entries;
        private static void EnterExpansion() => entries++;
        private static void Gates()
        {
            var fs = Realm(1);
            Isolate(fs, () =>
            {
                var s = fs.settlements.Single();
                int seed = Seed(0, .012f);
                Assign(fs, 1, s.Settlement.Tile);
                fs.treasury = 599;
                Trial(fs, s, seed, false, roll: false);
                fs.treasury = 1000;
                Settings.allowExpansion = false;
                Trial(fs, s, seed, false, roll: false);
                Settings.allowExpansion = true;
                var p = WorldParty.Launch(LWPartyDefOf.LW_Settlers, fs.faction, s.Settlement, null, Neighbourhood.Home.Tile);
                Trial(fs, s, seed, false, roll: false);
                p.Destroy();
                Occupy(fs.faction, Ranked(fs, s.Settlement.Tile, 1, s.Settlement.Tile, false), () => Trial(fs, s, seed, false));
            });
            float avg = C.initialAvgSettlements;
            C.initialAvgSettlements = 2;
            try
            {
                var capped = Realm(4);
                C.initialAvgSettlements = 10;
                Isolate(capped, () =>
                {
                    var sender = capped.settlements[0];
                    sender.population = capped.settlements.Max(x => x.population) + 50;
                    Assign(capped, 2, sender.Settlement.Tile);
                    int seed = Seed(0, .012f);
                    Check(Mode(capped) == 2, "S6c assigned cap subject");
                    Require(capped.settlements.Count < Expansion.Cap(C, capped), "SKIP below cap");
                    Trial(capped, sender, seed, true);
                    C.initialAvgSettlements = 2;
                    Require(Expansion.Cap(C, capped) == capped.settlements.Count, "SKIP cap");
                    Trial(capped, sender, seed, false, roll: false);
                });
            }
            finally { C.initialAvgSettlements = avg; }
            Hook(typeof(Expansion), "DailyStep", nameof(EnterExpansion));
            try
            {
                Settings.simulateEconomy = true;
                C.DailyStep();
                Require(entries == 1, "S6c economy on");
                Settings.simulateEconomy = false;
                C.DailyStep();
                Require(entries == 1 && Settings.allowExpansion, "S6c economy off");
            }
            finally
            {
                Settings.simulateEconomy = true;
                hooks.Unpatch(AccessTools.Method(typeof(Expansion), "DailyStep"), HarmonyPatchType.Prefix, hooks.Id);
            }
        }

        private static readonly List<(uint, uint, int)> frontierDraws = new();
        private static void AtFrontier() => frontierDraws.Add(RandomState());
        private static void StrayDraw() => _ = Rand.Value;

        /// <summary>Who draws in the daily step: the ordinary roll once, then far settling once if it is on and the settlers may travel,
        /// and nothing else. And the trials' own witness: a draw too many in the ordinary loop fails them.</summary>
        private static void Draws()
        {
            var fs = Realm(1);
            Isolate(fs, () =>
            {
                var s = fs.settlements.Single();
                int steps = 0;
                Hook(typeof(Frontier), nameof(Frontier.DailyPass), nameof(AtFrontier), nameof(AtFrontier));
                try
                {
                    foreach (bool travel in new[] { true, false })
                    foreach (float cut in new[] { .066f, .5f })
                    {
                        // The seeds of S6a that found nothing in any mode.
                        int seed = Seed(cut == .066f ? .04f : .066f, cut == .066f ? .066f : 1);
                        for (int mode = 0; mode <= 3; mode++)
                        {
                            Settings.worldParties = travel;
                            Assign(fs, mode, s.Settlement.Tile);
                            var after = new (uint, uint, int)[3];
                            Rand.PushState(seed);
                            try
                            {
                                for (int i = 0; i < after.Length; i++, _ = Rand.Value) after[i] = RandomState();
                            }
                            finally { Rand.PopState(); }
                            foreach (bool on in new[] { false, true })
                            {
                                string label = $"mode={mode} travel={travel} seed={seed} frontier={on}";
                                C.frontierEnabled = on;
                                frontierDraws.Clear();
                                (uint, uint, int) end;
                                Rand.PushState(seed);
                                try
                                {
                                    Expansion.DailyStep(C, 1);
                                    end = RandomState();
                                }
                                finally { Rand.PopState(); }
                                C.frontierEnabled = false;
                                steps++;
                                var expected = on ? new[] { after[1], after[travel ? 2 : 1] } : Array.Empty<(uint, uint, int)>();
                                Check(frontierDraws.SequenceEqual(expected) && end == after[on && travel ? 2 : 1],
                                    $"S6d draws {label}: frontier [{string.Join(" ", frontierDraws)}] end {end}, expected {string.Join(" ", after)}");
                                Require(fs.treasury == 1000 && !Settlers(fs).Any(), "SKIP S6d a second roll hit " + label);
                            }
                        }
                    }
                }
                finally { hooks.Unpatch(AccessTools.Method(typeof(Frontier), nameof(Frontier.DailyPass)), HarmonyPatchType.All, hooks.Id); }

                Settings.worldParties = true;
                Assign(fs, 0, s.Settlement.Tile);
                int before = errors.Count, quiet = Enumerable.Range(1, 1000).First(seed =>
                {
                    Rand.PushState(seed);
                    try { return Rand.Value > .5f && Rand.Value > .5f; }
                    finally { Rand.PopState(); }
                });
                Type[] ordinary = { typeof(PartyKindDef), typeof(Faction) };
                Trial(fs, s, quiet, false);
                Require(errors.Count == before, "S6d quiet trial");
                Hook(typeof(PartyBudget), nameof(PartyBudget.CountOf), after: nameof(StrayDraw), parameters: ordinary);
                try { Trial(fs, s, quiet, false); }
                finally { hooks.Unpatch(AccessTools.Method(typeof(PartyBudget), nameof(PartyBudget.CountOf), ordinary), HarmonyPatchType.Postfix, hooks.Id); }
                bool caught = errors.Count == before + 1 && errors[before].StartsWith("unexpected RNG");
                errors.RemoveRange(before, errors.Count - before);
                Check(caught, "S6d a stray draw in the ordinary loop went unnoticed");
                Report($"S6d steps={steps} stray draw caught={caught}");
            });
        }

        private static void Loss()
        {
            Require(first != null && second != null, "birth setup incomplete");
            var fs = C.StateFor(C.FactionById(first.Id));
            var birth = fs.settlements.Single(x => x.Settlement.ID == firstTownId);
            Require(birth.Settlement.Tile == firstTownTile, "S7 original town moved");
            var other = Ranked(fs, firstTownTile, 2, firstTownTile).First();
            Settlement town = SettlementOps.Found(fs.faction, other, 400);
            Reindex();
            SettlementOps.Capture(birth.Settlement, C.StateFor(C.FactionById(second.Id)).faction);
            Reindex();
            Check(Origin(fs) == firstTownTile && fs.settlements.Single().Settlement == town, "S7 transfer");
            Assign(fs, 1, firstTownTile);
            PlanetTile anchored = Pick(fs, other);
            Assign(fs, 1, PlanetTile.Invalid);
            var fallback = Pick(fs, other);
            Check(fallback.Valid && fallback != anchored, "S7 retained anchor");
            Assign(fs, 1, firstTownTile);
            void NoDispatch(FactionState subject, string reason)
            {
                Require(C.factionStates.Contains(subject) && subject.settlements.Count == 0, "S7 rebuild " + reason);
                // Offer one stale eligible sender so the empty-town gate cannot mask a missing faction guard.
                var stale = town.GetComponent<CompSettlementLife>();
                subject.settlements.Add(stale);
                try
                {
                    Isolate(subject, () => Trial(subject, stale, Seed(0, .012f), false, roll: false));
                }
                finally { subject.settlements.Remove(stale); }
            }
            var ghost = new FactionState { factionId = int.MaxValue, faction = fs.faction };
            Assign(ghost, 1, firstTownTile);
            C.factionStates.Add(ghost);
            Reindex();
            Check(ghost.faction == null && !C.livingStates.Contains(ghost) && Line?.Invoke(null, new object[] { ghost }) == null, "S7 unresolved");
            try { NoDispatch(ghost, "unresolved"); }
            finally { C.factionStates.Remove(ghost); }
            SettlementOps.Capture(town, birth.Settlement.Faction);
            Reindex();
            NoDispatch(fs, "defeated");
            Check(fs.faction.defeated && !C.livingStates.Contains(fs) && Line?.Invoke(null, new object[] { fs }) == null, "S7 defeat");
        }

        private static void Controls()
        {
            var parent = Realm(3);
            var founders = Realm(2);
            Faction f = founders.faction;
            f.TryAffectGoodwillWith(parent.faction, f.GoodwillToMakeHostile(parent.faction), false, false);
            Require(f.HostileTo(parent.faction), "SKIP liberation hostility");
            var tint = f.color;
            Birth(parent, "liberation", f);
            Check(Mode(founders) == 0 && tint == f.color, "S8 liberated");
            Faction arrived = Renewal.Arrive(C, f.def);
            Require(arrived != null, "SKIP renewal");
            var fs = C.StateFor(arrived);
            Check(Mode(fs) == 0 && arrived.color == null, "S8 arrival");
            var near = Inland().sender;
            Require(Flood(near, 16).Keys.Count(t => Distance(near, t) >= 4 && Distance(near, t) <= 11
                && Vacant(t) && Territory.CanFound(arrived, t)) >= 2, "SKIP no shuffle choice");
            PlanetTile generic;
            (uint, uint, int) end;
            Rand.PushState(159);
            try
            {
                var start = RandomState();
                Require(Expansion.TryFindSite(arrived, near, out generic) && generic.Valid, "S8 reference failed");
                end = RandomState();
                Require(end.Item2 > start.Item2, "S8 reference did not shuffle");
            }
            finally { Rand.PopState(); }
            Rand.PushState(159);
            try { Check(Pick(fs, near) == generic && RandomState() == end, "S8 shuffle"); }
            finally { Rand.PopState(); }
            Assign(fs, 1, near);
            var before = RandomState();
            int choice = Convert.ToInt32(Feature.GetMethod("Choose", Internal).Invoke(null, new object[] { fs.factionId }));
            var color = Feature.GetMethod("ChooseColor", Internal);
            var chosen = (Color)color.Invoke(null, new object[] { arrived, f, null });
            Check(choice == Mixed(fs.factionId) % 3 + 1 && Rgb(chosen) == Rgb(Expected(arrived, f, null, Find.FactionManager.AllFactions)), "S8 choice");
            Check((string)Line.Invoke(null, new object[] { fs }) == "LW_SplitDisposition_Line".Translate("LW_SplitDisposition_Homebound".Translate()).Resolve(), "S8 label");
            Check(RandomState() == before, "S8 reads drew RNG");
            var refs = Find.FactionManager.AllFactionsVisible.Where(x => !x.defeated && !x.IsPlayer && x != f && x != arrived).ToList();
            var old = refs.ToDictionary(x => x, x => x.color);
            try
            {
                foreach (bool exhaust in new[] { false, true })
                {
                    for (int i = 0; i < refs.Count; i++) refs[i].color = exhaust ? swatches[i % 6] : Color.white;
                    if (!exhaust) foreach (var x in refs) x.defeated = true;
                    chosen = (Color)color.Invoke(null, new object[] { arrived, f, null });
                    Check(Rgb(chosen) == Rgb(Expected(arrived, f, null, refs)), "S1 palette exhaustion=" + exhaust);
                    Check(!exhaust || refs.All(x => Rgb(x.Color) != Rgb(chosen)), "S1 a used colour was given again");
                    foreach (var x in refs) x.defeated = false;
                }
            }
            finally { foreach (var (x, value) in old) { x.color = value; x.defeated = false; } }
        }

        private static void Removal()
        {
            Reindex();
            var fs = C.livingStates.Last(x => C.legends.Any(r => Rise(r, x.factionId)) && x.settlements.Count == 1 && !Settlers(x).Any());
            Check(Mode(fs) > 0 && fs.faction.color.HasValue, "S10 missing saved split or tint");
            var town = fs.settlements.Single().Settlement;
            Isolate(fs, () =>
            {
                int seed = Seed(0, .012f);
                Rand.PushState(seed);
                try { Expansion.DailyStep(C, 1); }
                finally { Rand.PopState(); }
                Require(Settlers(fs).Single().phase == PartyPhase.Outbound && fs.treasury == 500, "S10 launch");
                Report($"removal town={town.ID} owner={fs.factionId} rgb={Rgb(fs.faction.Color):X6}");
                LivingWorldMod.PrepareForRemoval();
                Require(!WorldParty.All.Any() && C.preparedForRemoval, "S10 cleanup");
                fs.treasury = 1000;
                Rand.PushState(seed);
                try { Expansion.DailyStep(C, 1); }
                finally { Rand.PopState(); }
                Require(fs.treasury == 1000 && !Settlers(fs).Any(), "S10 suspended");
            });
            GameDataSaveLoader.SaveGame("LW-split-prepared");
        }

        // Breakaway legacy on the Factions card: the child's retained disposition with its earliest recorded new town at or after its
        // birth — same-log order (ticksAbs, id), no upper bound, winner carries a place; retained examples, never a live split.
        private static int s_id1 = -1, s_id2 = -1, s_id3 = -1, s_id4 = -1, s_idNone = -1;
        // Lategate survives the cull and becomes b2's example
        private static int s_culfordId = -1, s_baldwinId = -1, s_marrowId = -1, s_nowhereId = -1, s_lategateId = -1;
        private static string s_line3;

        private static void B01Legacy()
        {
            var comp = C;
            var b1 = Realm(1); // Homebound, birthplace lost: the example stands alone
            var b2 = Realm(1); // Expansionist: chronicle birthplace plus the resettled wording
            var b3 = Realm(1); // Migrants, legend-only birth: the Rise's place is the birthplace; a same-day founding is allowed
            var b4 = Realm(1); // zero completions at all: no example
            var nonchild = comp.livingStates.First(fs => Mode(fs) == 0 && fs.faction != null && !fs.faction.defeated);
            Faction parent = comp.livingStates.First(fs => fs != b1 && fs != b2 && fs != b3 && fs != b4).faction;
            Assign(b1, 1, PlanetTile.Invalid);
            Assign(b2, 2, PlanetTile.Invalid);
            Assign(b3, 3, PlanetTile.Invalid);
            int Ago(int days) => SimClock.TicksAbs - days * GenDate.TicksPerDay;
            ChronicleEntry Birth(FactionState fs, int days, string place)
            {
                var e = comp.chronicle.Record(LWChronicleDefOf.LW_Rebellion, "S11 birth", a: fs.faction, ticksAbs: Ago(days));
                if (place != null) e.placeName = place;
                return e;
            }
            ChronicleEntry Done(FactionState fs, int days, string place, ChronicleEventDef def)
            {
                var e = comp.chronicle.Record(def, "S11 completion", a: fs.faction, ticksAbs: Ago(days));
                e.placeName = place;
                return e;
            }
            var oldPolicy = LivingWorldMod.Settings.letterPolicy;
            LivingWorldMod.Settings.letterPolicy = LetterPolicy.Off;
            try
            {
                s_culfordId = Done(b1, 900, "Culford", LWChronicleDefOf.LW_SettlementFounded).id;
                s_baldwinId = Done(b1, 800, "Baldwin's Rest", LWChronicleDefOf.LW_SettlementFounded).id;
                Done(b1, 1100, "Prehistoric", LWChronicleDefOf.LW_SettlementFounded); // before the birth: never the child's
                Birth(b1, 1000, null); // the birthplace was lost
                Done(b1, 950, "Holdfast", LWChronicleDefOf.LW_SettlementCaptured); // a capture is not a completion
                s_marrowId = Done(b2, 400, "Marrowford", LWChronicleDefOf.LW_RuinResettled).id;
                s_lategateId = Done(b2, 100, "Lategate", LWChronicleDefOf.LW_SettlementFounded).id; // no upper cutoff — the earliest
                // completion after the cull
                Birth(b2, 500, "Halewick");
                LegendRecords.Add(comp, LegendKind.Rise, b3.faction, parent, 0, "Legendwell", "split");
                s_nowhereId = Done(b3, 0, "Nowhere", LWChronicleDefOf.LW_SettlementFounded).id;
                Done(b3, 1, "Yesterday", LWChronicleDefOf.LW_SettlementFounded); // before the Rise's (year, day): rejected
                Birth(b4, 200, "Emptymere"); // no completions at all
            }
            finally { LivingWorldMod.Settings.letterPolicy = oldPolicy; }
            s_id1 = b1.factionId; s_id2 = b2.factionId; s_id3 = b3.factionId; s_id4 = b4.factionId; s_idNone = nonchild.factionId;
            var page = new Page_Factions();
            // LegacyLine is an RNG-free read: bracketed cold (first call fills the cache) then warm (cache hit).
            Rand.PushState(159); float lR1 = Rand.Value; Rand.PopState();
            Rand.PushState(159);
            string lCold = page.LegacyLine(comp, b1);
            string lWarm = page.LegacyLine(comp, b1);
            float lR2 = Rand.Value;
            Rand.PopState();
            Check(lR1.Equals(lR2) && lCold == lWarm && lCold != null, $"LegacyLine consumed RNG or is not stable ({lR1} -> {lR2})");
            string Culford = comp.chronicle.entries.First(e => e.id == s_culfordId).DateString;
            string Marrow = comp.chronicle.entries.First(e => e.id == s_marrowId).DateString;
            string Nowhere = comp.chronicle.entries.First(e => e.id == s_nowhereId).DateString;
            Check(page.LegacyLine(comp, b1) == "Earliest recorded settlement — " + Culford + ", founded Culford", "S11 earliest " + page.LegacyLine(comp, b1));
            Check(page.LegacyLine(comp, b2) == "Broke away at Halewick. Earliest recorded settlement — " + Marrow + ", resettled Marrowford",
                "S12 breakaway+resettled " + page.LegacyLine(comp, b2));
            s_line3 = page.LegacyLine(comp, b3);
            Check(s_line3 == "Broke away at Legendwell. Earliest recorded settlement — " + Nowhere + ", founded Nowhere", "S13 legend-only birth " + s_line3);
            // null because b4 has no completions, not a cutoff
            Check(page.LegacyLine(comp, b4) == null, "S14 no completions " + page.LegacyLine(comp, b4));
            Check(page.LegacyLine(comp, nonchild) == null, "S15 non-child " + page.LegacyLine(comp, nonchild));
        }

        // Culls the two fixtures the reload must survive: the earliest completion advances to the next retained one, the only in-window
        // completion removes.
        private static void CullLegacy()
        {
            if (AutoTest.Plan != "splits" || s_id1 < 0) return;
            int before = C.chronicle.entries.Count;
            C.chronicle.entries.RemoveAll(e => e.id == s_culfordId || e.id == s_marrowId);
            // The snapshot taken after this hook must see the culled count.
            Check(C.chronicle.entries.Count == before - 2
                && !C.chronicle.entries.Any(e => e.id == s_culfordId || e.id == s_marrowId),
                $"S11 cull did not remove both legacy completions ({before} -> {C.chronicle.entries.Count})");
            C.chronicle.Revision++;
        }

        private static void B01LegacyReload()
        {
            var comp = C;
            var page = new Page_Factions();
            FactionState F1(int id) => C.FactionById(id) is Faction f ? C.StateFor(f) : null;
            string Baldwin = comp.chronicle.entries.FirstOrDefault(e => e.id == s_baldwinId)?.DateString;
            // b2's new example after the cull
            string Lategate = comp.chronicle.entries.FirstOrDefault(e => e.id == s_lategateId)?.DateString;
            Check(page.LegacyLine(comp, F1(s_id1)) == "Earliest recorded settlement — " + Baldwin + ", founded Baldwin's Rest",
                "S11 advance " + page.LegacyLine(comp, F1(s_id1)));
            // No upper cutoff: after Marrowford is culled, Lategate is b2's earliest completion and carries a place.
            Check(page.LegacyLine(comp, F1(s_id2)) == "Broke away at Halewick. Earliest recorded settlement — " + Lategate + ", founded Lategate",
                "S12 lategate example " + page.LegacyLine(comp, F1(s_id2)));
            Check(page.LegacyLine(comp, F1(s_id3)) == s_line3, "S13 stable " + page.LegacyLine(comp, F1(s_id3)));
            // still null, for the no-completions reason
            Check(page.LegacyLine(comp, F1(s_id4)) == null, "S14 still no completions " + page.LegacyLine(comp, F1(s_id4)));
            Check(page.LegacyLine(comp, F1(s_idNone)) == null, "S15 still non-child " + page.LegacyLine(comp, F1(s_idNone)));
        }
    }
}
