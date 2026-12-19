using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Xml.Linq;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace LivingWorld.Testing;

// Reflection only for new members and private entry points. The same cases run against the original 1x game.
internal static class SettingsChecks
{
    private static readonly FieldInfo Frequency = AccessTools.Field(typeof(LivingWorldSettings), "banditCampFrequency");
    private static readonly PropertyInfo Effective = AccessTools.Property(typeof(LivingWorldSettings), "BanditCampFrequency");
    private static readonly MethodInfo Spawn = AccessTools.Method(typeof(Camps), "SpawnStep");
    private static readonly MethodInfo Invalidate = AccessTools.Method(typeof(Camps), "InvalidateLive");
    private static readonly List<string> problems = new();
    private static readonly HashSet<int> parties = new(), letters = new();
    private static readonly HashSet<string> completed = new();
    internal static readonly float Maximum = (float)(AccessTools.Field(typeof(LivingWorldSettings), "BanditCampFrequencyMax")?.GetRawConstantValue() ?? 3f);
    private static readonly float[] factors = new[] { 0, .5f, 1, 1.25f, 2, 3 }.Where(m => m <= Maximum).ToArray();
    private static LivingWorldSettings Settings => LivingWorldMod.Stored;
    private static LivingWorldTuningDef Tune => Tuning.T;
    private static int Now => Find.TickManager.TicksGame;
    private static float Raw(LivingWorldSettings s) => (float)(Frequency?.GetValue(s) ?? 1f);
    private static float Value(LivingWorldSettings s) => (float)(Effective?.GetValue(s) ?? 1f);
    private static void Set(float value) => Frequency?.SetValue(Settings, value);
    private static void Record(string line) => Log.Message("[LivingWorld:settings] " + line);
    private static void Expect(bool ok, string message) { if (!ok) problems.Add(message); }
    private sealed class Skip(string reason) : Exception(reason);
    private static void Require(bool ok, string reason) { if (!ok) throw new Skip(reason); }

    internal static void Register()
    {
        if (AutoTest.Plan is "settings3x" or "settings2x" or "settings0x") RegisterExtreme();
        if (AutoTest.Plan != "settings") return;
        bool cost = GenCommandLine.CommandLineArgPassed("livingworld-settings-cost");
        AutoTest.OnBegin.Add(() =>
        {
            if (Frequency == null) Record("Missing banditCampFrequency, exercising legacy 1x at every requested value");
            Case("settings-config", Config);
            Case("history-years", HistoryYears);
            Case("settings-camp-rate", () => WithWorld(Rate));
            Case("settings-camp-caps", () => WithWorld(Caps));
            Case("settings-camp-lifecycle", () => WithWorld(Lifecycle));
            if (cost)
                Case("settings-camp-caps-cost", () => WithWorld(Cost));
        });
        RequireRoundTrip(() => CheckClean("before save"), CheckSave);
        AutoTest.Checks.Add(() =>
        {
            foreach (string name in new[] { "history-years", "settings-config", "settings-camp-rate", "settings-camp-caps", "settings-camp-lifecycle" })
                Expect(completed.Contains(name), "missing " + name);
            if (cost) Expect(completed.Contains("settings-camp-caps-cost"), "missing settings-camp-caps-cost");
            return Results();
        });
    }

    private static void RequireRoundTrip(Action before, Action after)
    {
        AutoTest.BeforeSave.Add(() => Case("settings-before-save", before));
        AutoTest.AfterReload.Add(() => Case("settings-reload", after));
    }

    private static IEnumerable<string> Results()
    {
        Expect(completed.Contains("settings-before-save"), "missing settings-before-save");
        Expect(completed.Contains("settings-reload"), "missing settings-reload");
        return problems;
    }

    private static void Case(string name, Action run)
    {
        int start = problems.Count;
        try { run(); Expect(completed.Add(name), "ran twice"); }
        catch (Skip e) { problems.Add("SKIP " + e.Message); }
        catch (Exception e) { problems.Add(e.ToString()); }
        for (int i = start; i < problems.Count; i++) problems[i] = name + " " + problems[i];
        Record((start == problems.Count ? "PASS " : "FAIL ") + name + " " + string.Join(" / ", problems.Skip(start)));
    }

    private static void CheckClean(string when)
    {
        Expect(!WorldParty.All.Any(p => parties.Contains(p.ID)), when + " fixture party survived");
        Expect(!Find.LetterStack.LettersListForReading.Any(l => letters.Contains(l.ID)), when + " fixture letter survived");
        Expect(!LivingWorldComponent.Instance.chronicle.entries.Any(e => e.defName == "LW_BanditCamp" || parties.Contains(e.worldObjectId)), when + " camp entry survived");
    }

    private static void CheckSave()
    {
        CheckClean("after reload");
        var save = XDocument.Load(Path.Combine(GenFilePaths.SavedGamesFolderPath, "LivingWorldAutotest.rws"));
        Expect(!save.Descendants("def").Any(d => d.Value == "LW_BanditCamp"), "camp entry in save");
        int parsed = 0;
        foreach (var id in save.Descendants("ID"))
        {
            string type = (string)id.Parent.Attribute("Class") ?? "";
            if (!int.TryParse(id.Value, out int n)) continue;
            if (type == typeof(WorldParty).FullName)
            {
                parsed++;
                Expect(!parties.Contains(n), $"party {n} in save");
            }
            if (type.Contains("Letter")) Expect(!letters.Contains(n), $"letter {n} in save");
        }
        Expect(parsed > 0, "no WorldParty IDs parsed from halfway save");
        Record($"parsed {parsed} WorldParty IDs, checked halfway save for {parties.Count} party IDs, {letters.Count} letter IDs and camp history");
    }

    private static LivingWorldSettings Read(string path)
    {
        LivingWorldSettings s = null;
        Scribe.loader.InitLoading(path);
        try { Scribe_Deep.Look(ref s, "ModSettings"); }
        finally { Scribe.loader.FinalizeLoading(); }
        return s;
    }

    private static void HistoryYears()
    {
        var before = RandomState();
        string path = Path.GetTempFileName();
        try
        {
            foreach (int? raw in new int?[] { null, -1, 0, 30, 100, 101, 300, 500, 501, 550, 551, int.MaxValue })
            {
                string field = raw.HasValue ? $"<historyYears>{raw}</historyYears>" : "";
                File.WriteAllText(path, $"<SettingsBlock><ModSettings Class=\"LivingWorld.LivingWorldSettings\">{field}</ModSettings></SettingsBlock>");
                var s = Read(path);
                int stored = Math.Clamp(raw ?? 2, 0, 550);
                Expect(s.historyYears == stored, $"read {raw} as {s.historyYears}");
                foreach (bool dev in new[] { false, true })
                {
                    int shown = Math.Min(stored, dev ? 550 : 100);
                    Expect(WorldHistory.EffectiveHistoryYears(raw ?? 2, dev) == shown, $"effective {raw} dev={dev}");
                    Expect(LivingWorldMod.HistoryAfterSlider(stored, shown, dev) == stored, $"idle {raw} dev={dev}");
                }
                Scribe.saver.InitSaving(path, "SettingsBlock");
                try { Scribe_Deep.Look(ref s, "ModSettings"); }
                finally { Scribe.saver.FinalizeSaving(); }
                Expect(Read(path).historyYears == stored, $"round trip {raw}");
            }
            Expect(LivingWorldMod.HistoryAfterSlider(501, 99, false) == 99 &&
                LivingWorldMod.HistoryAfterSlider(501, 550, true) == 550 &&
                LivingWorldMod.HistoryAfterSlider(50, 550, false) == 100, "slider edits");
            Expect(RandomState() == before, "history settings changed RNG");
        }
        finally { File.Delete(path); }
    }

    private static void Config()
    {
        string path = Path.GetTempFileName();
        LivingWorldSettings From(string fields)
        {
            File.WriteAllText(path, $"<SettingsBlock><ModSettings Class=\"LivingWorld.LivingWorldSettings\">{fields}</ModSettings></SettingsBlock>");
            return Read(path);
        }
        try
        {
            foreach (bool off in new[] { false, true })
            {
                var old = From("<npcVisitors>False</npcVisitors><historyYears>30</historyYears><maxParties>120</maxParties><worldTraffic>Bustling</worldTraffic><overlayMode>1</overlayMode>"
                    + (off ? "<banditCamps>False</banditCamps>" : ""));
                Expect(!old.npcVisitors && old.historyYears == 30 && old.maxParties == 120 && old.worldTraffic == WorldTraffic.Bustling
                    && old.overlayMode == WorldOverlayMode.Borders && old.banditCamps != off && Raw(old) == 1 && Value(old) == 1, $"v0.2.0 defaults, off={off}");
            }
            // v0.4 X: the three experimental display keys are additive — a config without them reads false, and explicit values survive a round trip.
            var missingKeys = From("");
            Expect(!missingKeys.showRobberyReports && !missingKeys.showRoadHistory && !missingKeys.showVisitorRecalls, "experimental displays default on");
            var picked = From("<showRobberyReports>True</showRobberyReports><showRoadHistory>True</showRoadHistory><showVisitorRecalls>False</showVisitorRecalls>");
            Expect(picked.showRobberyReports && picked.showRoadHistory && !picked.showVisitorRecalls, "experimental display keys not read");
            Scribe.saver.InitSaving(path, "SettingsBlock");
            try { Scribe_Deep.Look(ref picked, "ModSettings"); }
            finally { Scribe.saver.FinalizeSaving(); }
            var reloadedPicks = Read(path);
            Expect(reloadedPicks.showRobberyReports && reloadedPicks.showRoadHistory && !reloadedPicks.showVisitorRecalls, "experimental display keys lost on round trip");
            foreach (var (input, expected) in new (float, float)[] { (.5f,.5f), (0,0), (-0f,0), (1,1), (3,Maximum), (-5,0), (7,Maximum), (.3f,.25f),
                (.125f,0), (.375f,.5f), (.625f,.5f), (float.NaN,1), (float.PositiveInfinity,1), (float.NegativeInfinity,1) })
            {
                var s = From($"<banditCampFrequency>{input.ToString(CultureInfo.InvariantCulture)}</banditCampFrequency>");
                Expect(Raw(s) == expected && Value(s) == expected, $"load {input} got {Raw(s)}/{Value(s)}, expected {expected}");
                if (expected == 0) Expect(!float.IsNegative(Raw(s)) && !float.IsNegative(Value(s)), "negative zero on load");
                if (input == .5f)
                {
                    Scribe.saver.InitSaving(path, "SettingsBlock");
                    try { Scribe_Deep.Look(ref s, "ModSettings"); }
                    finally { Scribe.saver.FinalizeSaving(); }
                    Expect(File.ReadAllText(path).Contains("<banditCampFrequency>0.5</banditCampFrequency>"), "0.5 lost on save");
                    var reload = Read(path);
                    Expect(Raw(reload) == .5f && Value(reload) == .5f, "0.5 lost on reload");
                }
                Frequency?.SetValue(s, input);
                if (expected == 0) Expect(!float.IsNegative(Value(s)), "negative zero in getter");
                Expect(Value(s) == expected && (Frequency == null || Raw(s).Equals(input)), $"effective getter {input}");
            }
        }
        finally { File.Delete(path); }
    }

    private static (ulong, int) RandomState()
    {
        Traverse rand = Traverse.Create(typeof(Rand));
        return (rand.Property("StateCompressed").GetValue<ulong>(), rand.Field("stateStack").GetValue<Stack<ulong>>().Count);
    }

    private static float Draw(int tick, int salt = 0x4c570ba1)
    {
        Rand.PushState(Gen.HashCombineInt(tick, Gen.HashCombineInt(salt, GenText.StableStringHash(Find.World.info.seedString))));
        try { return Rand.Value; }
        finally { Rand.PopState(); }
    }

    // One source, no traffic, no real arrivals. Each trial owns every party added synchronously since the snapshot,
    // including the last launch made by production (which would otherwise reserve the source for the next case).
    private sealed class Fixture
    {
        internal readonly LivingWorldComponent comp = LivingWorldComponent.Instance;
        internal readonly HashSet<WorldParty> initial = new(WorldParty.All);
        internal readonly List<Settlement> origins = new();
        internal readonly List<PlanetTile> near = new(), far = new();
        internal CompSettlementLife town;
        internal Settlement Source => town.Settlement;
        internal float surplus, radius;
        internal float[] stock;
        internal int tick;
        internal void Clear()
        {
            foreach (WorldParty p in WorldParty.All.ToArray())
                if (!initial.Contains(p))
                {
                    parties.Add(p.ID);
                    if (!p.Destroyed) p.Destroy();
                }
            Invalidate.Invoke(null, null);
            if (stock == null) return;
            town.garrison = surplus;
            Array.Copy(stock, town.stock, stock.Length);
            Expect(Camps.CountBands() == 0 && Camps.Live == 0, "camp survived cleanup");
        }

        internal void Setup(Map home)
        {
            var towns = comp.factionStates.Where(fs => Camps.Eligible(fs.faction))
                .SelectMany(fs => fs.settlements.Where(s => s.Active && s.Settlement is { Spawned: true } t && t.Faction == fs.faction)
                    .Select(s => (fs, s))).ToList();
            foreach (var (_, s) in towns) s.garrison = 0;
            foreach (var (fs, s) in towns.OrderBy(x => Camps.DistanceToColony(x.s.Settlement.Tile)))
            {
                var at = s.Settlement.Tile;
                if (at.Layer != home.Tile.Layer || Camps.DistanceToColony(at) < 8) continue;
                Tune.banditNearRadius = Camps.DistanceToColony(at) + 1;
                if (!Camps.PickTile(at, PlanetTile.Invalid, fs.faction, true, true, out var target, true)
                    || Camps.DistanceToColony(target) >= Camps.DistanceToColony(at)) continue;
                town = s;
                surplus = Mathf.Max(400, SettlementEconomy.TargetGarrison(s, fs) * .6f + 100);
                stock = (float[])s.stock.Clone();
                s.garrison = surplus;
                Require(Military.HasSurplus(s, fs), "source below surplus");
                radius = Tune.banditNearRadius;
                break;
            }
            Require(town != null, "no eligible town with a reachable free corridor tile nearer the colony");
            origins.AddRange(Find.WorldObjects.Settlements.Where(t => t.Spawned && t != Source && t.Tile.Layer == home.Tile.Layer));
            for (tick = 90000; Draw(tick) >= .5f; tick += GenDate.TicksPerDay) { }
            comp.campEver = true;
            comp.campClockStartTick = Now;
            Tune.banditClearChance = 0;
            Chances(1, 0);
            Set(1);
            Trial("positive control", true);
            Clear();
        }

        internal void Tiles(int n, int distant = 0)
        {
            Require(origins.Count >= n + distant, "too few distinct occupant origins");
            var pool = new List<PlanetTile>();
            Territory.PassableWithin(Neighbourhood.Home.Tile, 12, pool);
            near.Clear();
            near.AddRange(pool.Where(t => Camps.NearColony(t) && Camps.TileOk(t)).Take(n));
            far.Clear();
            foreach (var origin in origins)
            {
                if (far.Count >= distant) break;
                Territory.PassableWithin(origin.Tile, 4, pool);
                far.AddRange(pool.Where(t => !Camps.NearColony(t) && !far.Contains(t) && Camps.TileOk(t)).Take(distant - far.Count));
            }
            Require(near.Count == n && far.Count == distant, $"cannot stage {n}/{distant} distinct near/far tiles");
        }

        internal WorldParty Stage(PlanetTile at, int i, bool returning = false, bool sameOrigin = false)
        {
            var p = WorldParty.Launch(LWPartyDefOf.LW_WarBand, Source.Faction, sameOrigin ? Source : origins[i], null, at);
            parties.Add(p.ID);
            p.mission = Camps.Camp;
            p.strength = p.strengthPaid = Mathf.Max(200, Tune.banditStrengthMin);
            p.Tile = at;
            if (returning) p.phase = PartyPhase.Returning;
            else p.campUntilTick = Now + GenDate.TicksPerDay;
            Invalidate.Invoke(null, null);
            return p;
        }

        internal WorldParty Trial(string label, bool allow, int days = 12, bool pity = false, bool daily = false, int? now = null, List<double> timings = null)
        {
            int before = Camps.StatSpawned, previous = Camps.StatPity, count = Camps.CountBands(), local = Camps.CountNear();
            bool ever = comp.campEver;
            var old = WorldParty.All.ToHashSet();
            var rng = RandomState();
            long start = Stopwatch.GetTimestamp();
            if (daily) Camps.DailyStep(comp);
            else Spawn.Invoke(null, new object[] { comp, now ?? tick, days });
            timings?.Add(Stopwatch.GetElapsedTime(start).TotalMilliseconds);
            Expect(rng == RandomState(), label + " changed random state or depth");
            var added = WorldParty.All.Where(p => !old.Contains(p)).ToArray();
            foreach (var p in added) parties.Add(p.ID);
            int delta = allow ? 1 : 0;
            Expect(Camps.StatSpawned - before == delta && added.Length == delta && Camps.CountBands() == count + delta,
                $"{label} expected {delta} launch, got {Camps.StatSpawned - before}/{added.Length}");
            Expect(Camps.StatPity == previous + (pity ? 1 : 0) && comp.campEver == (ever || allow && !Camps.TestNoColony), label + " pity/flag");
            Expect(Camps.CountNear() == local + (Camps.TestNoColony ? 0 : delta), label + " near reservations");
            foreach (var p in added)
                Expect(Camps.IsCamp(p) && p.originId == Source.ID && p.destinationTile.Valid && Camps.NearColony(p.destinationTile) != Camps.TestNoColony, label + " wrong party, origin or target");
            return added.FirstOrDefault();
        }
    }

    private static void Chances(float near, float far) => (Tune.banditSpawnChanceNear, Tune.banditSpawnChanceFar) = (near, far);

    private static void WithWorld(Action<Fixture> run)
    {
        var f = new Fixture();
        var c = f.comp;
        var home = Neighbourhood.Home;
        Require(c?.CanAllocate == true && home != null && Find.Maps.Count(m => m.IsPlayerHome && m.Tile.Valid) == 1, "need one home and an allocating world");
        c.RebuildIndexes(seedMissing: true);
        Require(Camps.Enabled && Settings.worldParties && PartyBudget.CanLaunchPeaceful(LWPartyDefOf.LW_WarBand), "camps, workers or peaceful slot unavailable");
        Require(Camps.CountBands() == 0 && Camps.TrafficTiles == 0 && !Camps.TestNoColony && Camps.TestRefusedTiles.Count == 0 && Camps.TestColonyDays == null, "dirty camps, traffic or test overrides");
        var original = (c.campEver, c.campClockStartTick, Settings.figures, Settings.banditCamps, Settings.maxParties, Raw(Settings));
        var tuning = (Tune.banditSpawnChanceNear, Tune.banditSpawnChanceFar, Tune.banditClearChance, Tune.banditNearRadius);
        var counters = (Camps.StatSpawned, Camps.StatPity, Camps.StatPursed, Camps.StatReleased, Camps.StatRoams, Camps.StatMessages, Camps.StatChronicled);
        var launched = new Dictionary<string, int>(WorldParty.StatLaunchedBy);
        var saved = c.chronicle.Snapshot();
        var previous = Find.LetterStack.LettersListForReading.ToHashSet();
        var garrisons = c.factionStates.SelectMany(fs => fs.settlements).Distinct().ToDictionary(s => s, s => s.garrison);
        Rand.PushState(1735);
        try
        {
            Settings.figures = false;
            f.Setup(home);
            run(f);
        }
        finally
        {
            f.Clear();
            foreach (var l in Find.LetterStack.LettersListForReading.ToArray())
                if (!previous.Contains(l)) { letters.Add(l.ID); Find.LetterStack.RemoveLetter(l); }
            Expect(letters.Count == 0 && Camps.StatMessages == counters.StatMessages && Camps.StatChronicled == counters.StatChronicled
                && c.chronicle.entries.SequenceEqual(saved.entries), "fixture generated a letter, message or Chronicle event");
            c.chronicle.Restore(saved);
            foreach (var pair in garrisons) pair.Key.garrison = pair.Value;
            (c.campEver, c.campClockStartTick, Settings.figures, Settings.banditCamps, Settings.maxParties, _) = original;
            Set(original.Item6);
            (Tune.banditSpawnChanceNear, Tune.banditSpawnChanceFar, Tune.banditClearChance, Tune.banditNearRadius) = tuning;
            (Camps.StatSpawned, Camps.StatPity, Camps.StatPursed, Camps.StatReleased, Camps.StatRoams, Camps.StatMessages, Camps.StatChronicled) = counters;
            WorldParty.StatLaunchedBy.Clear();
            foreach (var pair in launched) WorldParty.StatLaunchedBy.Add(pair.Key, pair.Value);
            Camps.TestNoColony = false;
            Camps.TestColonyDays = null;
            Camps.TestRefusedTiles.Clear();
            Camps.ClearTraffic();
            Rand.PopState();
        }
    }

    private static void Rate(Fixture f)
    {
        foreach (bool near in new[] { true, false })
        {
            Camps.TestNoColony = !near;
            Require(Camps.PickTile(f.Source.Tile, PlanetTile.Invalid, f.Source.Faction, near, true, out _, near), $"no tile for near={near}");
            Chances(near ? 1 : 0, near ? 0 : 1);
            f.Trial("pass control", true);
            f.Clear();
            float p = near ? .1f : .003f;
            Chances(near ? p : 0, near ? 0 : p);
            var ticks = new List<int>();
            var intervals = new HashSet<int>();
            for (int day = 1; day <= 20000 && ticks.Count < factors.Length; day++)
            {
                int tick = day * GenDate.TicksPerDay + GenDate.TicksPerDay / 2;
                float draw = Draw(tick);
                if (intervals.Add(factors.Count(m => draw >= m * p))) ticks.Add(tick);
            }
            Expect(ticks.Count == factors.Length, "missing draw interval");
            int previous = -1;
            foreach (float m in factors)
            {
                Set(m);
                int start = Camps.StatSpawned;
                var decisions = new List<string>();
                foreach (int tick in ticks)
                {
                    float draw = Draw(tick);
                    bool expected = m == 1 ? draw < p : m > 0 && draw < Math.Min(1, p * m);
                    decisions.Add($"{tick}/{draw:R}/{(expected ? 1 : 0)}");
                    f.Trial($"p={p} m={m} tick={tick}", expected, now: tick);
                    f.Clear();
                }
                int total = Camps.StatSpawned - start;
                Record($"rate p={p} m={m} count={total} tick/draw/expected {string.Join(" ", decisions)}");
                Expect(total > previous && (m != 0 || total == 0) && (m != 1 || total > 0), $"p={p} m={m} total {total} after {previous}");
                previous = total;
            }
        }
    }

    // Constrain the real picker, for both a far source and an expired dwell, to one eligible near tile.
    private static PlanetTile Corridor(Fixture f, PlanetTile from, bool alreadyNear)
    {
        Camps.TestRefusedTiles.Clear();
        var pool = new List<PlanetTile>();
        Territory.PassableWithin(from, 16, pool);
        float distance = Camps.DistanceToColony(from);
        var target = pool.Where(t => Camps.DistanceToColony(t) < distance && Find.WorldGrid.ApproxDistanceInTiles(from, t) is >= 3 and <= 12
            && Camps.TileOk(t) && Find.WorldReachability.CanReach(from, t)).OrderBy(Camps.DistanceToColony).FirstOrDefault(PlanetTile.Invalid);
        Require(target.Valid, "no closer free corridor tile");
        Tune.banditNearRadius = alreadyNear ? distance + 1 : (Camps.DistanceToColony(target) + distance) / 2;
        foreach (var t in pool) if (t != target) Camps.TestRefusedTiles.Add(t.tileId);
        Require(Camps.NearColony(from) == alreadyNear && Camps.NearColony(target)
            && Camps.PickTile(from, PlanetTile.Invalid, f.Source.Faction, alreadyNear, true, out var picked) && picked == target
            && !Camps.PickTile(from, PlanetTile.Invalid, f.Source.Faction, alreadyNear, false, out _), "near-only picker control failed");
        return target;
    }

    private static void Caps(Fixture f)
    {
        var cap = AccessTools.Method(typeof(Camps), "ScaledCampCap");
        if (cap != null)
            foreach (var (b, m, expected) in new (int, float, int)[] { (0,3,0), (1,.25f,1), (2,1.25f,3), (6,1.25f,8), (int.MaxValue,3,int.MaxValue) })
                Expect((int)cap.Invoke(null, new object[] { b, m }) == expected, $"cap {b} at {m}");
        f.Tiles(3);
        foreach (var (n, m, allow) in new (int, float, bool)[] { (1,1,true), (1,.5f,false), (2,1.25f,true), (2,1,false), (2,2,true), (3,2,true), (3,1.25f,false) })
        {
            for (int i = 0; i < n; i++) f.Stage(f.near[i], i);
            Expect(Camps.CountNear() == n && Camps.CountBands() == n, "near setup");
            Set(m);
            f.Trial($"near {n} at {m}", allow);
            f.Clear();
        }
        Camps.TestNoColony = true;
        Chances(0, 1);
        f.Tiles(0, 8);
        foreach (var (n, m, allow) in new (int, float, bool)[] { (3,1,true), (3,.5f,false), (6,1.25f,true), (6,1,false), (7,1.25f,true), (8,2,true), (8,1.25f,false) })
        {
            for (int i = 0; i < n; i++) f.Stage(f.far[i], i, returning: true);
            Expect(Camps.CountNear() == 0 && Camps.CountBands() == n, "returning setup");
            Set(m);
            f.Trial($"world {n} at {m}", allow);
            f.Clear();
        }
        Camps.TestNoColony = false;
        foreach (bool fallback in new[] { true, false })
        {
            Chances(0, fallback ? 0 : 1);
            f.Tiles(2);
            foreach (float m in new[] { 1.25f, 1f })
            {
                for (int i = 0; i < 2; i++) f.Stage(f.near[i], i);
                if (!fallback) Corridor(f, f.Source.Tile, false);
                Expect(Camps.CountNear() == 2 && Camps.CountBands() == 2, "placement setup");
                f.comp.campEver = false;
                Set(m);
                f.Trial($"fallback={fallback} at {m}", m > 1, pity: fallback && m > 1);
                f.Clear();
                Camps.TestRefusedTiles.Clear();
                Tune.banditNearRadius = f.radius;
            }
        }

        Chances(1, 0);
        Set(2);
        f.comp.campEver = true;
        f.Trial("budget control", true);
        f.Clear();
        int max = Settings.maxParties;
        Settings.maxParties = Enumerable.Range(1, max).Last(v => PartyBudget.PeacefulCeiling(v) == WorldParty.All.Count);
        Expect(!PartyBudget.CanLaunchPeaceful() && PartyBudget.CanLaunchNpc(), "peaceful budget setup");
        f.Trial("peaceful ceiling", false);
        f.comp.campEver = false;
        int prior = Camps.StatPity;
        var launched = f.Trial("pity at peaceful ceiling", true, pity: true);
        int near = launched != null && Camps.NearColony(launched.destinationTile) ? 1 : 0;
        Expect(UpgradeChecks.PityLaunched(near, Camps.StatPity - prior, f.comp.campEver) &&
            !UpgradeChecks.PityLaunched(0, 0, false) && !UpgradeChecks.PityLaunched(0, 1, true) &&
            !UpgradeChecks.PityLaunched(1, 0, true) && !UpgradeChecks.PityLaunched(1, 1, false),
            "upgrade missed pity or credited unrelated traffic");
        f.Clear();
        f.Trial("no repeat at peaceful ceiling", false);
        Settings.maxParties = max;
        f.Trial("budget restored", true);
        f.Clear();
        f.Stage(f.near[0], 0, sameOrigin: true);
        f.Trial("occupied origin", false);
        f.Clear();
        f.Trial("origin restored", true);
        f.Clear();

        var pool = new List<PlanetTile>();
        Territory.PassableWithin(f.Source.Tile, 5, pool);
        var from = pool.FirstOrDefault(t => Camps.TileOk(t) && Camps.DistanceToColony(t) >= 8 && !f.near.Contains(t), PlanetTile.Invalid);
        Require(from.Valid, "no free dwell outside the radius");
        foreach (var (n, m, here, allow) in new (int, float, bool, bool)[] { (1,1,false,true), (1,.5f,false,false), (2,1.25f,false,true), (2,1,false,false), (0,0,false,false), (0,0,true,true) })
        {
            Set(m);
            for (int i = 0; i < n; i++) f.Stage(f.near[i], i);
            WorldParty p = f.Stage(from, n, sameOrigin: true);
            var target = Corridor(f, from, here);
            Expect(Camps.CountNear() == n + (here ? 1 : 0) && Camps.CountBands() == n + 1, "roam setup");
            int tick = Now;
            while (Draw(Gen.HashCombineInt(p.ID, tick), 0x4c570ba5) >= .4f) tick++;
            p.campUntilTick = tick;
            var rng = RandomState();
            int before = Camps.StatRoams;
            Camps.Step(p, tick);
            Expect(rng == RandomState() && Camps.StatRoams == before + (allow ? 1 : 0) && !p.Destroyed && !p.Camping
                && (allow ? p.phase == PartyPhase.Outbound && p.destinationTile == target : p.phase == PartyPhase.Returning), $"roam {n} at {m} here={here} expected {allow}");
            f.Clear();
            Camps.TestRefusedTiles.Clear();
            Tune.banditNearRadius = f.radius;
        }
    }

    private static void Lifecycle(Fixture f)
    {
        Set(Maximum);
        foreach (int day in new[] { 1, 2, 3 })
        {
            f.Trial($"startup day {day}", day == 3, day);
            f.Clear();
        }
        Chances(0, 0);
        foreach (var (m, day) in new (float, int)[] { (.5f,24), (1,12), (1.25f,10), (2,6), (3,4) })
        {
            if (m > Maximum) continue;
            Set(m);
            f.comp.campEver = false;
            f.Trial($"early {m}", false, day - 1);
            f.Clear();
            f.comp.campEver = false;
            f.Trial($"due {m}", true, day, pity: true);
            f.Clear();
            f.Trial($"replay {m}", false, day);
            f.Clear();
            f.comp.campEver = false;
            f.Trial($"flag cleared {m}", true, day, pity: true);
            f.Clear();
        }
        Set(0);
        f.comp.campEver = false;
        f.Trial("zero fallback", false, 40);
        f.Clear();
        Chances(1, 0);
        f.comp.campEver = true;
        f.Trial("zero ordinary", false, 40);
        f.Clear();
        f.comp.campClockStartTick = -1;
        f.comp.campEver = false;
        f.Trial("start clock", false, daily: true);
        int start = f.comp.campClockStartTick;
        Expect(Camps.Enabled && start == Now, "zero did not start clock");
        Set(1);
        Camps.TestColonyDays = 12;
        Chances(0, 0);
        var band = f.Trial("resume clock", true, pity: true, daily: true);
        Expect(f.comp.campClockStartTick == start, "clock reset on resume");
        if (band != null)
        {
            Set(0);
            band.Tile = band.destinationTile;
            int id = band.ID, until = band.campUntilTick = Now + GenDate.TicksPerDay;
            Invalidate.Invoke(null, null);
            f.Trial("zero with existing camp", false, daily: true);
            Camps.Step(band, Now);
            Expect(!band.Destroyed && band.ID == id && band.campUntilTick == until && Camps.Live == 1, "zero ended dwell");
            band.campEngagedTick = Now;
            Camps.Step(band, Now);
            Expect(band.campEngagedTick == Now && band.Camping, "zero ended fight");
            Settings.banditCamps = false;
            Camps.Step(band, Now);
            Expect(band.campEngagedTick == Now && band.Camping && !band.Destroyed, "checkbox ended fight");
            band.campEngagedTick = -1;
            Camps.Step(band, Now);
            Expect(!band.Destroyed && !band.Camping && band.phase == PartyPhase.Returning && band.Origin == f.Source, "failed to release");
            Settings.banditCamps = true;
        }
        f.Clear();
        Set(Maximum);
        Chances(1, 0);
        f.comp.campClockStartTick = -1;
        f.comp.campEver = false;
        using (SimClock.History(-GenDate.TicksPerDay)) f.Trial("history", false, daily: true);
        Expect(f.comp.campClockStartTick == -1 && !f.comp.campEver, "history changed clock or flag");
    }

    private static void Cost(Fixture f)
    {
        Set(Maximum);
        Camps.TestColonyDays = 12;
        int near = (int)(2 * Maximum), world = (int)(6 * Maximum);
        f.Tiles(near, world - near);
        foreach (int n in new[] { near - 1, near })
        {
            var samples = new List<double>();
            for (int i = -3; i < 30; i++)
            {
                int count = 0;
                foreach (var tile in f.near.Take(n).Concat(f.far)) f.Stage(tile, count++);
                Require(PartyBudget.CanLaunchPeaceful(LWPartyDefOf.LW_WarBand), "no peaceful room after staging");
                Expect(Camps.Live == count && Camps.CountBands() == count && Camps.CountNear() == n, "cost setup");
                f.Trial($"cost {n}/{count}", n < near, daily: true, timings: i < 0 ? null : samples);
                Expect(Camps.Live == count && Camps.CountNear() == near && Camps.CountBands() == world, "cost result");
                f.Clear();
            }
            Report($"capacity {n}/{n + world - near}", samples);
        }
    }

    private static void Report(string name, List<double> samples, bool check = true, bool peak = true)
    {
        if (samples.Count == 0) { Expect(!check, name + " missing samples"); return; }
        samples.Sort();
        int n = samples.Count;
        double median = (samples[n/2] + samples[(n-1)/2]) / 2, p95 = samples[(int)Math.Ceiling(.95 * n) - 1], max = samples[^1];
        Record($"{name} n={n} median={median:F4} p95={p95:F4} max={max:F4} ms sorted={string.Join(",", samples.Select(x => x.ToString("F4")))}");
        if (check) Expect(p95 <= 10 && (!peak || max <= 40), $"{name} p95={p95:F3} max={max:F3} ms over budget");
    }

    // Only the two live plans install timers. Keep day buckets across the halfway reload, without world references.
    private sealed class Day
    {
        internal int tries, all;
        internal double tryMs, allMs;
    }

    private static readonly Dictionary<int, Day> ambush = new();
    private static readonly List<double> launches = new(), idle = new();
    private static float requested, initial;
    private static int firstDay, homeTile, hourly, daily, beforeReload, firstNear = -1;
    private static (int near, int world) dailyPeak, hourlyPeak, launchPeak;
    private static Harmony observers;

    private static void RegisterExtreme()
    {
        requested = AutoTest.Plan switch { "settings3x" => 3, "settings2x" => 2, _ => 0 };
        AutoTest.OnBegin.Add(() =>
        {
            initial = Raw(Settings);
            Set(requested);
            firstDay = GenDate.DaysPassed;
            homeTile = Neighbourhood.Home?.Tile.tileId ?? -1;
            CheckExtreme("begin");
            observers = new Harmony("urekd.livingworld.settings.extreme");
            HarmonyMethod Hook(string name) => new(typeof(SettingsChecks), name);
            observers.Patch(AccessTools.Method(typeof(Pawn), nameof(Pawn.Kill)), prefix: Hook(nameof(Survive)));
            observers.Patch(AccessTools.Method(typeof(Camps), nameof(Camps.DailyStep)), Hook(nameof(StartDay)), Hook(nameof(EndDay)));
            foreach (string method in new[] { "TryAmbush", "AmbushAll" })
                observers.Patch(AccessTools.Method(typeof(Camps), method), Hook(nameof(StartAmbush)), Hook(nameof(EndAmbush)));
        });
        AutoTest.Hourly.Add(() => { hourly++; Observe(ref hourlyPeak); });
        RequireRoundTrip(() =>
        {
            CheckExtreme("before save");
            beforeReload = launches.Count + idle.Count;
        }, () => CheckExtreme("reload"));
        AutoTest.DailyMetrics.Add(() =>
        {
            daily++;
            Observe(ref dailyPeak);
            if (firstNear < 0 && Camps.Camped().Any(p => Camps.NearColony(p.Tile))) firstNear = GenDate.DaysPassed - firstDay;
            return $"settings first-near={firstNear} factor={Value(Settings)}";
        });
        AutoTest.Checks.Add(ExtremeResults);
    }

    private static void CheckExtreme(string phase)
    {
        float actual = Value(LivingWorldMod.Settings);
        Record($"{phase} requested={requested} effective={actual}");
        Expect(actual == requested, $"{phase} effective {actual} expected {requested}");
        Expect(Neighbourhood.Home != null && Camps.Enabled, phase + " missing home or camps disabled");
    }

    private static bool Survive(Pawn __instance) => !(__instance.Faction == Faction.OfPlayer && __instance.RaceProps.Humanlike);

    private static void Observe(ref (int near, int world) peak)
    {
        if (Neighbourhood.Home?.Tile.tileId != homeTile && !problems.Contains("lost home")) problems.Add("lost home");
        peak = (Math.Max(peak.near, Camps.CountNear()), Math.Max(peak.world, Camps.CountBands()));
    }

    private static void StartDay(out (int count, long start) __state) => __state = (Camps.StatSpawned, Stopwatch.GetTimestamp());

    private static void EndDay((int count, long start) __state)
    {
        double ms = Stopwatch.GetElapsedTime(__state.start).TotalMilliseconds;
        bool launched = Camps.StatSpawned > __state.count;
        (launched ? launches : idle).Add(ms);
        if (launched) Observe(ref launchPeak);
        Expect(Camps.Enabled && LivingWorldComponent.Instance.campClockStartTick >= 0, "inactive live step");
        Record($"day={GenDate.DaysPassed} step={ms:F4} launch={launched} near={Camps.CountNear()} world={Camps.CountBands()}");
    }

    private static void StartAmbush(out long __state) => __state = Stopwatch.GetTimestamp();

    private static void EndAmbush(MethodBase __originalMethod, long __state)
    {
        double ms = Stopwatch.GetElapsedTime(__state).TotalMilliseconds;
        int day = GenDate.DaysPassed;
        if (!ambush.TryGetValue(day, out var a)) ambush[day] = a = new Day();
        if (__originalMethod.Name == "TryAmbush") { a.tries++; a.tryMs += ms; }
        else { a.all++; a.allMs += ms; }
    }

    private static IEnumerable<string> ExtremeResults()
    {
        try
        {
            var c = LivingWorldComponent.Instance;
            int towns = c.factionStates.Where(fs => Camps.Eligible(fs.faction)).Sum(fs => fs.settlements.Count(s => s.Active && s.Settlement.Spawned && Camps.NearColony(s.Settlement.Tile)));
            Record($"towns={towns} first-near={firstNear} spawned={Camps.StatSpawned} pity={Camps.StatPity} daily={daily}/{dailyPeak} hourly={hourly}/{hourlyPeak} launches={launchPeak} beforeReload={beforeReload}");
            Expect(daily == 30 && hourly >= 30 * 24 && beforeReload > 0 && beforeReload < launches.Count + idle.Count
                && launches.Count + idle.Count == 30 && launches.Count == Camps.StatSpawned, "missing steps or occupancy samples");
            foreach (var peak in new[] { dailyPeak, hourlyPeak, launchPeak })
                Expect(peak.near <= 2 * requested && peak.world <= 6 * requested, $"peak {peak} exceeds limits");
            Expect(requested == 0 ? Camps.StatSpawned == 0 && Camps.StatPity == 0 && Camps.CountBands() == 0 && c.campClockStartTick >= 0
                : Camps.StatSpawned > 0 && ambush.Values.Any(a => a.tries > 0) && ambush.Values.Any(a => a.all > 0), "unexpected launches or missing ambush calls");
            Report("daily", launches.Concat(idle).ToList());
            Report("launch", launches, false);
            Report("idle", idle, false);
            var totals = new List<double>();
            for (int d = firstDay; d <= GenDate.DaysPassed; d++)
            {
                var a = ambush.GetValueOrDefault(d) ?? new Day();
                Record($"day={d} TryAmbush={a.tries}/{a.tryMs:F4} AmbushAll={a.all}/{a.allMs:F4} calls/ms");
                totals.Add(a.tryMs + a.allMs);
            }
            Report("ambush", totals, peak: false);
        }
        finally
        {
            Set(initial);
            observers?.UnpatchAll(observers.Id);
        }
        return Results();
    }
}
