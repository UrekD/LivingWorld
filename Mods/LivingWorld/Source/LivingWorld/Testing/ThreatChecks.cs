using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;
using static System.FormattableString;

namespace LivingWorld.Testing;

/// <summary>
/// Plan threats-world (specs/town-threats.md, slice 1a): what a threat does to a town, who waits for it, what keeps it away, and that it moves no random number of the
/// game. The fights are driven hour by hour with ticks of the test's own, so 2 days are enough; three threats are in the halfway save. The rate bench
/// (<see cref="ThreatBench"/>) runs last. Every case puts the towns, the parties and the settings back.
/// </summary>
internal static partial class ThreatChecks
{
    private const string T = "[LivingWorld:threats] ";
    private const int Hour = GenDate.TicksPerHour, Day = GenDate.TicksPerDay, ExpectedCases = 29;

    /// <summary>The table of the spec, written out again: the plan must see a tuning value that moved.</summary>
    private static readonly (TownThreatKind kind, int warn, int fight, float people, float garrison, float food, float prosperity, float scar)[] Table =
    [
        (TownThreatKind.Manhunters, 24, 24, 0.03f, 0.50f, 0.10f, 0.05f, 0.2f),
        (TownThreatKind.Insects, 48, 72, 0.05f, 0.60f, 0.35f, 0.10f, 0.4f),
        (TownThreatKind.Mechanoids, 36, 24, 0.08f, 0.70f, 0.15f, 0.15f, 0.6f),
    ];

    private static readonly List<string> problems = new List<string>(), skipped = new List<string>();
    private static int cases;

    private sealed class Skip(string why) : Exception(why);

    internal static void Register()
    {
        AutoTest.DailyMetrics.Add(TownThreats.MetricsLine);
        AutoTest.BeforeSave.Add(PlantForSave);
        AutoTest.AfterReload.Add(CheckReload);
        AutoTest.Checks.Add(Run);
    }

    private static IEnumerable<string> Run()
    {
        var x = new X();
        if (!x.Find())
        {
            problems.Add("threats: no town of an enemy of everybody within reach of a town of a faction that is no enemy of the colony");
            return problems;
        }
        Log.Message($"{T}town {x.t.Settlement.Label} of {x.enemy.Name}, bands from {x.from.Settlement.Label} of {x.attacker.Name}");
        foreach (var row in Table)
        {
            Case(x, $"table-{row.kind}-lost", () => TableCase(x, row, won: false));
            Case(x, $"table-{row.kind}-won", () => TableCase(x, row, won: true));
        }
        Case(x, "disturbed", () => Disturbed(x));
        Case(x, "floor", () => Floor(x));
        Case(x, "settle", () => SettleCase(x));
        Case(x, "map", () => MapCase(x));
        Case(x, "drops", () => Drops(x));
        Case(x, "switch-off", () => SwitchOff(x));
        Case(x, "hold-camp", () => HoldCamp(x));
        Case(x, "hold-no-window", () => HoldNoWindow(x));
        Case(x, "hold-hired", () => HoldHired(x));
        Case(x, "hold-no-room", () => HoldNoRoom(x));
        Case(x, "hold-gives-up", () => HoldGivesUp(x));
        Case(x, "siege-words", () => SiegeWords(x));
        Case(x, "hire-paid", () => HirePaid(x));
        Case(x, "hire-no-room", () => HireNoRoom(x));
        Case(x, "hire-refund", () => HireRefund(x));
        Case(x, "call-no-room", () => CallNoRoom(x));
        Case(x, "gates", () => Gates(x));
        Case(x, "blocked", () => BlockedCase(x));
        Case(x, "land", () => Land(x));
        Case(x, "rolls", () => RollsCase(x));
        Case(x, "frequency", () => FrequencyCase(x));
        Case(x, "makers", () => Makers(x));
        Case(x, "census", () => CensusCase(x));
        if (cases != ExpectedCases) problems.Add($"threats: {cases} cases ran, {ExpectedCases} were expected");
        if (!reloadChecked) problems.Add("threats: the threats in the halfway save were never compared");
        problems.AddRange(ThreatBench.Run());
        Log.Message($"{T}cases={cases} problems={problems.Count} skipped={(skipped.Count == 0 ? "none" : string.Join("; ", skipped))}");
        return problems;
    }

    // ---- The fixture ---------------------------------------------------------------------------------------------

    /// <summary>What a town has that a threat or a battle can change.</summary>
    private sealed class TownState
    {
        private readonly CompSettlementLife life;
        private readonly float population, garrison, prosperity, sackSeverity;
        private readonly float[] stock;
        private readonly int sackedTicks, lastFightTicks, lastThreatTicks, sickSince, originalFactionId, risingUntil;
        private readonly SickKind sickKind;

        internal TownState(CompSettlementLife life)
        {
            this.life = life;
            (population, garrison, prosperity, sackSeverity, stock) = (life.population, life.garrison, life.prosperity, life.sackSeverity, (float[])life.stock.Clone());
            (sackedTicks, lastFightTicks, lastThreatTicks) = (life.sackedTicks, life.lastFightTicks, life.lastThreatTicks);
            (sickKind, sickSince, originalFactionId, risingUntil) = (life.sickKind, life.sickSince, life.originalFactionId, life.risingUntil);
        }

        internal void Restore()
        {
            (life.population, life.garrison, life.prosperity, life.sackSeverity) = (population, garrison, prosperity, sackSeverity);
            Array.Copy(stock, life.stock, stock.Length);
            (life.sackedTicks, life.lastFightTicks, life.lastThreatTicks) = (sackedTicks, lastFightTicks, lastThreatTicks);
            (life.sickKind, life.sickSince, life.originalFactionId, life.risingUntil) = (sickKind, sickSince, originalFactionId, risingUntil);
        }
    }

    private sealed class X
    {
        internal readonly LivingWorldComponent comp = LivingWorldComponent.Instance;
        internal CompSettlementLife t, from;
        internal Faction enemy, attacker;
        /// <summary>How the last threat ended.</summary>
        internal string ended;
        internal readonly List<string> refused = new List<string>();

        private readonly List<TownState> towns = new List<TownState>();
        private readonly HashSet<WorldParty> parties = new HashSet<WorldParty>();
        private readonly List<HireContract> hires = new List<HireContract>();
        private readonly List<Action> undo = new List<Action>();
        private ChronicleLog.State chronicle;
        private int clock;
        private (bool threats, float often, bool sieges, bool parties, int max) settings;
        private (float near, float range, float manhunters, float insects, float mechanoids) tuning;

        /// <summary>The nearest pair of a town whose faction fights everybody and a town of a faction that is at war with it, no enemy of the colony and in reach of its envoys, so that the same pair serves a hired band.</summary>
        internal bool Find()
        {
            float best = Military.MaxRaidRange;
            HashSet<int> marched = TownThreats.MarchedOn();
            if (PlayerDiplomacy.DeskHome() is not { } home) return false;
            foreach (CompSettlementLife target in comp.activeSettlements)
            {
                Faction f = target.Settlement.Faction;
                if (!f.HostileTo(Faction.OfPlayer) || TownThreats.BlockedWhy(comp, target, Now, marched) != null) continue;
                foreach (CompSettlementLife source in comp.activeSettlements)
                {
                    Faction a = source.Settlement.Faction;
                    if (!Diplomacy.Diplomatic(a) || a.HostileTo(Faction.OfPlayer) || !Military.CanLaunchBand(a, source, target)) continue;
                    float d = Verse.Find.WorldGrid.ApproxDistanceInTiles(source.Settlement.Tile, target.Settlement.Tile);
                    if (d > best || !Verse.Find.WorldReachability.CanReach(source.Settlement.Tile, target.Settlement.Tile)
                        || home.Tile.Layer != source.Settlement.Tile.Layer || !Verse.Find.WorldReachability.CanReach(home.Tile, source.Settlement.Tile)) continue;
                    (best, t, from, enemy, attacker) = (d, target, source, f, a);
                }
            }
            if (t == null) return false;
            foreach (CompSettlementLife s in comp.activeSettlements) towns.Add(new TownState(s));
            parties.AddRange(WorldParty.All);
            hires.AddRange(comp.hires);
            chronicle = comp.chronicle.Snapshot();
            clock = comp.threatClockStartTick;
            LivingWorldSettings s0 = LivingWorldMod.Stored;
            settings = (s0.townThreats, s0.townThreatFrequency, s0.sieges, s0.worldParties, s0.maxParties);
            LivingWorldTuningDef d0 = Tuning.T;
            tuning = (d0.threatNearChance, d0.threatNearRange, d0.threatManhunterChance, d0.threatInsectChance, d0.threatMechanoidChance);
            return true;
        }

        /// <summary>The value is put back when the case ends.</summary>
        internal void Undo(Action back) => undo.Add(back);

        internal void Clean()
        {
            for (int i = undo.Count - 1; i >= 0; i--) undo[i]();
            undo.Clear();
            TownThreats.ResetStatics();
            TownThreats.TestEnded = (_, _, why) => ended = why;
            TownThreats.TestRefused = (_, why) => refused.Add(why);
            ended = null;
            refused.Clear();
            comp.lw_townThreats = null;
            comp.threatClockStartTick = clock;
            foreach (WorldParty p in WorldParty.All.ToArray())
                if (!parties.Contains(p) && !p.Destroyed) p.Destroy();
            comp.hires.Clear();
            comp.hires.AddRange(hires);
            comp.chronicle.Restore(chronicle);
            foreach (TownState s in towns) s.Restore();
            LivingWorldSettings s0 = LivingWorldMod.Stored;
            (s0.townThreats, s0.townThreatFrequency, s0.sieges, s0.worldParties, s0.maxParties) = settings;
            LivingWorldTuningDef d0 = Tuning.T;
            (d0.threatNearChance, d0.threatNearRange, d0.threatManhunterChance, d0.threatInsectChance, d0.threatMechanoidChance) = tuning;
            Battle.TestNoFall = false;
            Sieges.ResetStatics();
        }
    }

    private static int Now => Find.TickManager.TicksGame;

    /// <summary>A day long after the landing, for what counts days: the game itself is two days old, and a tick below 0 means never.</summary>
    private static int Later => Now + 100 * Day;

    private static void Case(X x, string id, Action body)
    {
        cases++;
        AutoTest.Heartbeat("threats " + id);
        try
        {
            x.Clean();
            // A town big enough for a camp before its walls, full, and never plundered.
            Stage(x.t);
            Battle.TestNoFall = true;
            (LivingWorldMod.Stored.townThreats, LivingWorldMod.Stored.sieges, LivingWorldMod.Stored.worldParties) = (true, true, true);
            LivingWorldMod.Stored.townThreatFrequency = 1f;
            body();
        }
        catch (Skip s)
        {
            skipped.Add($"{id} ({s.Message})");
            problems.Add($"{id}: skipped, {s.Message}"); // every case is required
            Log.Message($"{T}{id}: SKIP ({s.Message})");
        }
        catch (Exception e)
        {
            problems.Add($"{id}: threw {e.GetType().Name}: {e.Message}");
            Log.Message($"{T}{id}: threw {e}");
        }
        finally
        {
            try
            {
                x.Clean();
                TownThreats.ResetStatics();
            }
            catch (Exception e)
            {
                problems.Add($"{id}: the clean-up threw {e.GetType().Name}: {e.Message}");
            }
            AutoTest.EndCase();
        }
    }

    private static void Expect(string id, bool ok, string message)
    {
        if (ok) return;
        problems.Add($"{id}: {message}");
        Log.Message($"{T}{id}: {message}");
    }

    private static void Near(string id, string what, float value, float wanted, float tolerance) =>
        Expect(id, Mathf.Abs(value - wanted) <= tolerance, Invariant($"{what} is {value:F3}, not {wanted:F3}"));

    private static void Stage(CompSettlementLife life)
    {
        life.population = 200f;
        life.garrison = TownMaps.GarrisonGoal(life);
        life.prosperity = 0.8f;
        life.stock[LWDefOf.LW_Food.index] = 1000f;
        life.sackSeverity = 0f;
        life.sackedTicks = life.lastFightTicks = FactionState.Never;
        life.lastThreatTicks = -1;
    }

    private static string AnyAnimal => DefDatabase<PawnKindDef>.AllDefsListForReading.First(k => k.RaceProps?.Animal == true).defName;

    /// <summary>A threat to this town in its warning, as the rolls make one; its id is one whose rolls end the way asked for against a full garrison.</summary>
    private static TownThreat Plant(LivingWorldComponent comp, CompSettlementLife life, TownThreatKind kind, int start, bool won)
    {
        int id;
        float attack, defence;
        do
        {
            id = comp.NextId();
            (attack, defence) = TownThreats.Rolls(Camps.Salted(id));
        }
        while (won ? attack > defence - 0.02f : attack < defence + 0.02f);
        TownThreatTuning t = TownThreats.TuningOf(kind);
        int fight = start + Mathf.RoundToInt(t.warnHours * Hour);
        var r = new TownThreat
        {
            id = id, townId = life.parent.ID, kind = kind, animal = kind == TownThreatKind.Manhunters ? AnyAnimal : null,
            startTick = start, fightTick = fight, endTick = fight + Mathf.RoundToInt(t.fightHours * Hour),
        };
        (comp.lw_townThreats ??= new List<TownThreat>()).Add(r);
        life.lastThreatTicks = start;
        return r;
    }

    /// <summary>A fight that starts now and goes on for so many hours.</summary>
    private static TownThreat Fight(X x, int hours, bool won = true)
    {
        TownThreat r = Plant(x.comp, x.t, TownThreatKind.Manhunters, Now - 24 * Hour, won);
        TownThreats.HourlyStep(x.comp, Now);
        if (r.phase != TownThreatPhase.Fight || !TownThreats.HoldsBattle(x.t.Settlement)) throw new InvalidOperationException("the fight did not start");
        r.endTick = Now + hours * Hour;
        return r;
    }

    /// <summary>Hour by hour from this tick until no threat is left; the tick of the last step.</summary>
    private static int Drive(LivingWorldComponent comp, int tick, Action<int> hour = null)
    {
        for (int h = 0; h < 400; h++, tick += Hour)
        {
            TownThreats.HourlyStep(comp, tick);
            if (comp.lw_townThreats == null) return tick;
            hour?.Invoke(tick);
        }
        throw new InvalidOperationException("a threat was still open after 400 hours");
    }

    // ---- The fight -----------------------------------------------------------------------------------------------

    private static void TableCase(X x, (TownThreatKind kind, int warn, int fight, float people, float garrison, float food, float prosperity, float scar) row, bool won)
    {
        string id = $"table-{row.kind}-{(won ? "won" : "lost")}";
        float full = x.t.garrison;
        int start = Now;
        TownThreat r = Plant(x.comp, x.t, row.kind, start, won);
        int end = Drive(x.comp, start, tick =>
        {
            float ahead = r.AttackAt(tick) - r.DefenceAt(tick);
            if (r.phase == TownThreatPhase.Fight && (won ? ahead > 0.01f : ahead < -0.01f))
                Expect(id, false, Invariant($"the loser is ahead {(tick - r.fightTick) / Hour} hours into the fight (attack {r.AttackAt(tick):F1}, defence {r.DefenceAt(tick):F1})"));
            if (r.phase == TownThreatPhase.Warning && (Mathf.Abs(x.t.garrison - full) > 0.001f || tick - start >= row.warn * Hour))
                Expect(id, false, $"the warning cost something or was longer than {row.warn} hours");
        });
        Expect(id, end - start == (row.warn + row.fight) * Hour, $"it was over after {(end - start) / Hour} hours, not {row.warn + row.fight}");
        Expect(id, x.ended == (won ? "won" : "lost"), $"it ended as '{x.ended}'");
        float share = won ? r.attack / r.defence : 1f;
        Near(id, "people", x.t.population, 200f * (1f - (won ? 0.01f * share : row.people)), 1f);
        Near(id, "garrison", x.t.garrison, full * (1f - (won ? 0.3f * share : row.garrison)), 1f);
        Near(id, "food", x.t.Stock(LWDefOf.LW_Food), 1000f * (won ? 1f : 1f - row.food), 1f);
        Near(id, "prosperity", x.t.prosperity, 0.8f - (won ? 0f : row.prosperity), 0.001f);
        Near(id, "scar", x.t.Scar(), won ? 0f : row.scar, 0.01f);
        Expect(id, x.t.lastFightTicks == FactionState.Never, "the fight counts as a battle between factions");
    }

    /// <summary>The garrison regrows, a band leaves and troops return while the town fights: the threat still takes what was fixed at its start, no more and no less.</summary>
    private static void Disturbed(X x)
    {
        TownThreat r = Plant(x.comp, x.t, TownThreatKind.Mechanoids, Now - 36 * Hour, won: false);
        float garrison = x.t.garrison, people = x.t.population, food = x.t.Stock(LWDefOf.LW_Food), band = 0.2f * garrison;
        int n = 0;
        Drive(x.comp, Now, _ =>
        {
            n++;
            x.t.garrison += 2f;
            x.t.population += 0.5f;
            x.t.stock[LWDefOf.LW_Food.index] += 3f;
            if (n == 5) x.t.garrison -= band;
            if (n == 15) x.t.garrison += band + 40f; // its own and some of an ally's
        });
        Expect("disturbed", n == 24, $"the fight had {n} hours, not 24");
        Near("disturbed", "garrison", x.t.garrison, garrison * 0.3f + 2f * n + 40f, 1f);
        Near("disturbed", "people", x.t.population, people * 0.92f + 0.5f * n, 1f);
        Near("disturbed", "food", x.t.Stock(LWDefOf.LW_Food), food * 0.85f + 3f * n, 1f);
        Near("disturbed", "what the garrison lost", r.tookGarrison, 0.7f * garrison, 0.1f);
    }

    /// <summary>A threat never takes a town below the smallest a town can be.</summary>
    private static void Floor(X x)
    {
        float min = Tuning.T.minPopulation;
        foreach (float people in new[] { min + 0.3f, min - 2f })
        {
            x.t.population = people;
            x.t.garrison = TownMaps.GarrisonGoal(x.t);
            Plant(x.comp, x.t, TownThreatKind.Mechanoids, Now, won: false);
            Drive(x.comp, Now);
            Expect("floor", x.ended == "lost", $"it ended as '{x.ended}'");
            Near("floor", $"a town of {people:F1} people", x.t.population, Mathf.Min(people, min), 0.001f);
        }
    }

    /// <summary>The town's map is made while the threat is open: what was lost so far stays lost, nothing else comes (the map itself: <see cref="MapCase"/>).</summary>
    private static void SettleCase(X x)
    {
        Plant(x.comp, x.t, TownThreatKind.Insects, Now, won: false);
        float full = x.t.garrison;
        TownThreats.HourlyStep(x.comp, Now + 47 * Hour);
        TownThreats.Settle(x.comp, x.t.Settlement, Now + 47 * Hour);
        Expect("settle", x.ended == "attacked" && x.comp.lw_townThreats == null, $"in the warning it ended as '{x.ended}'");
        Near("settle", "the garrison after a warning", x.t.garrison, full, 0.001f);

        TownThreat r = Plant(x.comp, x.t, TownThreatKind.Insects, Now, won: false);
        x.ended = null;
        for (int h = 48; h <= 80; h++) TownThreats.HourlyStep(x.comp, Now + h * Hour);
        TownThreats.Settle(x.comp, x.t.Settlement, Now + 84 * Hour); // half of the 72 hours
        Expect("settle", x.ended == "attacked" && x.comp.lw_townThreats == null, $"in the fight it ended as '{x.ended}'");
        Near("settle", "the garrison after half a fight", x.t.garrison, full * 0.7f, 1f);
        Near("settle", "the food after half a fight", x.t.Stock(LWDefOf.LW_Food), 825f, 1f);
        Near("settle", "prosperity after half a fight", x.t.prosperity, 0.8f, 0.001f);
        Expect("settle", x.t.sackedTicks == FactionState.Never, "half a fight left a scar");
        Expect("settle", r.tookPeople > 0f, "half a fight took no people");
    }

    /// <summary>The colony attacks between two hourly steps: making the town's map ends the fight with its losses to the minute, and nothing starts at a town with a map.</summary>
    private static void MapCase(X x)
    {
        const string id = "map";
        Settlement s = x.t.Settlement;
        float full = x.t.garrison;
        TownThreat r = Plant(x.comp, x.t, TownThreatKind.Manhunters, Now - 36 * Hour - Hour / 2, won: false);
        for (int h = 12; h >= 0; h--) TownThreats.HourlyStep(x.comp, Now - h * Hour - Hour / 2);
        float due = r.loseGarrison * (Now - r.fightTick) / (r.endTick - r.fightTick);
        Expect(id, r.phase == TownThreatPhase.Fight && r.tookGarrison > 0f && r.tookGarrison < due - 0.01f, "the fight is not between two hourly steps");
        TownMapChecks.PawnBaseline baseline = TownMapChecks.PawnBaseline.Take();
        var made = new List<Pawn>();
        Map map = null;
        try
        {
            TownMapChecks.ResetStaleKcsgLayout();
            map = GetOrGenerateMapUtility.GetOrGenerateMap(s.Tile, new IntVec3(150, 1, 150), null);
            LongEventDrain.Drain("threats");
            if (map == null || !s.HasMap) throw new InvalidOperationException("the town has no map");
            made.AddRange(map.mapPawns.AllPawnsSpawned.Where(p => p.Faction == s.Faction));
            Expect(id, x.ended == "attacked" && x.comp.lw_townThreats == null, $"with the map made the threat ended as '{x.ended}'");
            Near(id, "what the garrison lost", r.tookGarrison, due, 0.01f);
            Near(id, "the garrison", x.t.garrison, full - due, 0.01f);
            x.t.lastThreatTicks = -1;
            string why = TownThreats.BlockedWhy(x.comp, x.t, Later, TownThreats.MarchedOn());
            Expect(id, why == "map", $"a town with a map: '{why}'");
        }
        finally
        {
            TownMapChecks.Dispose(map, s, baseline, made);
        }
        string after = TownThreats.BlockedWhy(x.comp, x.t, Later, TownThreats.MarchedOn());
        Expect(id, after == null, $"the map is gone: '{after}'");
    }

    private static void Drops(X x)
    {
        Plant(x.comp, x.t, TownThreatKind.Manhunters, Now, won: false).animal = "LW_NoSuchAnimal";
        TownThreats.HourlyStep(x.comp, Now);
        Expect("drops", x.ended == "no attackers" && x.comp.lw_townThreats == null, $"an animal that is not in the game ended as '{x.ended}'");
        Plant(x.comp, x.t, TownThreatKind.Manhunters, Now, won: false).townId = -5;
        TownThreats.HourlyStep(x.comp, Now);
        Expect("drops", x.ended == "gone" && x.comp.lw_townThreats == null, $"a town that is not in the world ended as '{x.ended}'");
        Near("drops", "the garrison", x.t.garrison, TownMaps.GarrisonGoal(x.t), 0.01f);

        // The insects leave the world in the middle of a fight; the animals at another town go on.
        Plant(x.comp, x.t, TownThreatKind.Insects, Now - 48 * Hour, won: false);
        Plant(x.comp, x.from, TownThreatKind.Manhunters, Now, won: false);
        TownThreats.HourlyStep(x.comp, Now);
        FactionField(x, "ofInsects");
        TownThreats.HourlyStep(x.comp, Now + Hour);
        Expect("drops", x.ended == "no attackers" && x.comp.lw_townThreats is { Count: 1 }, $"without the insect faction the insects ended as '{x.ended}' and {x.comp.lw_townThreats?.Count ?? 0} threats are open, not 1");

        // The animal's mod was removed between two sessions: after the load nothing speaks of the pack any more, before any hour has passed.
        x.comp.lw_townThreats = null;
        x.ended = null;
        TownThreat gone = Plant(x.comp, x.t, TownThreatKind.Manhunters, Now, won: false), stays = Plant(x.comp, x.from, TownThreatKind.Manhunters, Now, won: false);
        (gone.animal, gone.told) = ("LW_NoSuchAnimal", true);
        var told = Told(() => TownThreats.ReconcileLoadedWorld(x.comp));
        Expect("drops", x.comp.lw_townThreats is { Count: 1 } left && left[0] == stays && ThreatNews.TownLine(x.t) == null, $"after a load without the animal {x.comp.lw_townThreats?.Count ?? 0} threats are open and the town's tab says '{ThreatNews.TownLine(x.t)}'");
        Expect("drops", x.ended == null && told.letters.Count + told.messages.Count == 0, $"the pack without its animal ended as '{x.ended}' and gave {Show(told)}");
    }

    /// <summary>Off, in the settings window and in a save: the open threats are gone before an hour passes, with what they took, and turning it on again revives none.</summary>
    private static void SwitchOff(X x)
    {
        const string id = "switch-off";
        LivingWorldMod mod = LoadedModManager.GetMod<LivingWorldMod>();
        string file = (string)AccessTools.Method(typeof(LoadedModManager), "GetSettingsFilename").Invoke(null, [mod.Content.FolderName, mod.GetType().Name]);
        byte[] was = File.Exists(file) ? File.ReadAllBytes(file) : null;
        x.Undo(() =>
        {
            if (was == null) File.Delete(file);
            else File.WriteAllBytes(file, was);
        });
        foreach (bool load in new[] { false, true })
        {
            string when = load ? "a load" : "the settings window";
            Stage(x.t);
            float full = x.t.garrison;
            Plant(x.comp, x.t, TownThreatKind.Mechanoids, Now - 48 * Hour, won: false);
            for (int h = 12; h >= 0; h--) TownThreats.HourlyStep(x.comp, Now - h * Hour); // half of the 24 hours
            float left = x.t.garrison, food = x.t.Stock(LWDefOf.LW_Food);
            Expect(id, TownThreats.HoldsBattle(x.t.Settlement) && left < full - 1f, $"before {when} there is no fight that cost something");
            x.ended = null;
            LivingWorldMod.Stored.townThreats = false;
            if (load) TownThreats.ReconcileLoadedWorld(x.comp);
            else mod.WriteSettings();
            Expect(id, x.comp.lw_townThreats == null && x.ended == "off", $"after {when} with the switch off {x.comp.lw_townThreats?.Count ?? 0} threats are open (ended as '{x.ended}')");
            LivingWorldMod.Stored.townThreats = true;
            if (!load) mod.WriteSettings();
            Expect(id, !TownThreats.HoldsBattle(x.t.Settlement), $"turned on again after {when} the fight is back");
            TownThreats.HourlyStep(x.comp, Now + Hour);
            Near(id, $"the garrison after {when}", x.t.garrison, left, 0.001f);
            Near(id, $"the food after {when}", x.t.Stock(LWDefOf.LW_Food), food, 0.001f);
            Expect(id, x.t.sackedTicks == FactionState.Never, $"{when} left a scar");
        }
    }

    // ---- Who waits for the fight ---------------------------------------------------------------------------------

    private static WorldParty Launch(X x, float strength)
    {
        x.from.garrison = 5000f;
        if (Military.LaunchBand(x.comp, x.comp.StateFor(x.attacker), x.from, x.t, strength).party is not { } band) throw new InvalidOperationException("no band could be launched");
        Near("launch", "the garrison left at home", x.from.garrison, 5000f - strength, 0.01f);
        return band;
    }

    private static void Arrive(WorldParty band)
    {
        band.Tile = ((Settlement)band.Destination).Tile;
        if (band.kind.Worker.ArrivedAtDestination(band)) band.Disband();
    }

    /// <summary>The band stands before the town, whole, and no battle was fought.</summary>
    private static void Waits(string id, WorldParty band, float strength, int battles, string when)
    {
        Expect(id, !band.Destroyed && band.Besieging, $"{when} the band does not wait");
        Near(id, $"{when} the band's strength", band.strength, strength, 0.01f);
        Near(id, $"{when} the strength it was paid", band.strengthPaid, strength, 0.01f);
        Expect(id, HistoryTotals.Battles == battles, $"{when} a battle was fought");
    }

    /// <summary>Ends the open threat and lets the camp take its next step.</summary>
    private static void EndThreat(X x, TownThreat r, WorldParty band)
    {
        TownThreats.HourlyStep(x.comp, r.endTick);
        Expect("end", !TownThreats.HoldsBattle(x.t.Settlement), "the town still holds the battle after the fight");
        Sieges.Step(band, Mathf.Max(band.siegeUntilTick, r.endTick) + 1);
    }

    /// <summary>A band with a window: it camps, waits past the window while the fight goes on, takes no food meanwhile, and storms once afterwards.</summary>
    private static void HoldCamp(X x)
    {
        const string id = "hold-camp";
        WorldParty band = Launch(x, 150f);
        TownThreat r = Fight(x, 100);
        int battles = HistoryTotals.Battles, window = Sieges.WindowTicks(x.t);
        Expect(id, window > 0, "a town of 200 people has no window");
        Arrive(band);
        Waits(id, band, 150f, battles, "on arrival");
        Expect(id, band.siegeUntilTick == Now + window, $"the camp is set for {band.siegeUntilTick - Now} ticks, not {window}");
        Expect(id, Sieges.StateOf(band, Now) == SiegeState.Waiting, $"the camp's state is {Sieges.StateOf(band, Now)}");
        Expect(id, Sieges.StormTick(band, Now) == r.endTick, "the storm is not told for the end of the fight");
        Expect(id, !Sieges.StatePhrase(band, Now).NullOrEmpty(), "the waiting camp has no words");
        float food = x.t.Stock(LWDefOf.LW_Food), garrison = x.t.garrison;
        Sieges.Step(band, band.siegeUntilTick + 10 * Hour);
        Waits(id, band, 150f, battles, "past its window");
        Near(id, "the food while two enemies wait for each other", x.t.Stock(LWDefOf.LW_Food), food, 0.001f);
        Near(id, "the garrison", x.t.garrison, garrison, 0.001f);
        int end = r.endTick;
        r.endTick = Now + Hour;
        Expect(id, Sieges.StormTick(band, Now) == band.siegeUntilTick, "a fight shorter than the window changes the storm");
        r.endTick = end;
        EndThreat(x, r, band);
        Expect(id, HistoryTotals.Battles == battles + 1, $"{HistoryTotals.Battles - battles} battles were fought after the fight, not 1");
        Near(id, "the garrison left at home", x.from.garrison, 4850f, 0.01f);
    }

    /// <summary>With sieges off a band fights on arrival, but not into a threat's fight; a warning holds nobody.</summary>
    private static void HoldNoWindow(X x)
    {
        const string id = "hold-no-window";
        LivingWorldMod.Stored.sieges = false;
        WorldParty band = Launch(x, 150f);
        TownThreat r = Fight(x, 24);
        int battles = HistoryTotals.Battles, told = Sieges.StatCampMessages;
        Arrive(band);
        Waits(id, band, 150f, battles, "on arrival");
        Expect(id, Sieges.StatCampMessages == told, "a camp was announced at a town without a window");
        Sieges.Step(band, Now + 5 * Hour);
        Waits(id, band, 150f, battles, "five hours later");
        EndThreat(x, r, band);
        Expect(id, HistoryTotals.Battles == battles + 1, $"{HistoryTotals.Battles - battles} battles were fought after the fight, not 1");

        Stage(x.t);
        battles = HistoryTotals.Battles;
        band = Launch(x, 150f);
        Plant(x.comp, x.t, TownThreatKind.Insects, Now, won: true);
        Arrive(band);
        Expect(id, HistoryTotals.Battles == battles + 1, "a warning held the band back");
        Expect(id, x.comp.lw_townThreats is { Count: 1 }, "the battle ended the threat");
    }

    private static HireContract Hire(X x, WorldParty band)
    {
        var c = new HireContract
        {
            id = x.comp.NextId(), hirerId = x.attacker.loadID, enemyId = x.enemy.loadID, sourceId = x.from.parent.ID, targetId = x.t.parent.ID, hirerName = x.attacker.Name,
            enemyName = x.enemy.Name, sourceName = x.from.Settlement.Label, targetName = x.t.Settlement.Label, quotedStrength = band.strength, sentStrength = band.strength,
            phase = HirePhase.Marching, bandId = band.ID, createdTick = Now,
        };
        band.recordId = c.id;
        x.comp.hires.Add(c);
        return c;
    }

    /// <summary>A band the colony hired never camps, except here; the contract ends once, with the storm.</summary>
    private static void HoldHired(X x)
    {
        const string id = "hold-hired";
        WorldParty band = Launch(x, 150f);
        HireContract c = Hire(x, band);
        TownThreat r = Fight(x, 24);
        int battles = HistoryTotals.Battles;
        Arrive(band);
        Waits(id, band, 150f, battles, "on arrival");
        Expect(id, c.phase == HirePhase.Marching && !c.completed, $"the contract of the waiting band is {c.phase}");
        EndThreat(x, r, band);
        Expect(id, HistoryTotals.Battles == battles + 1, $"{HistoryTotals.Battles - battles} battles were fought after the fight, not 1");
        Expect(id, c.completed && c.phase == HirePhase.Done, $"after the storm the contract is {c.phase}");
    }

    /// <summary>No room for a band on the map means a battle at once: at a held town nobody marches, nobody pays, nobody fights.</summary>
    private static void HoldNoRoom(X x)
    {
        const string id = "hold-no-room";
        FactionState state = x.comp.StateFor(x.attacker);
        x.t.prosperity = 10000f; // the best target there is
        bool wanted = Military.PickTarget(x.comp, state, x.from) == x.t;
        Fight(x, 24);
        Expect(id, wanted, "the town is no target before the threat either");
        Expect(id, Military.PickTarget(x.comp, state, x.from) == x.t, "with room for a band the held town is no target");
        LivingWorldMod.Stored.maxParties = 0;
        Expect(id, Military.PickTarget(x.comp, state, x.from) != x.t, "without room for a band the held town is still a target");
        int battles = HistoryTotals.Battles;
        foreach (bool parties in new[] { true, false })
        {
            LivingWorldMod.Stored.worldParties = parties;
            x.from.garrison = 5000f;
            BandLaunch sent = Military.LaunchBand(x.comp, state, x.from, x.t, 150f);
            Expect(id, sent.party == null && !sent.instant && HistoryTotals.Battles == battles, "a battle was fought at once at a held town");
            Near(id, "the garrison at home", x.from.garrison, 5000f, 0.001f);
        }
        TownThreats.Settle(x.comp, x.t.Settlement, Now);
        Expect(id, Military.LaunchBand(x.comp, state, x.from, x.t, 150f).instant, "after the fight the battle at once is not back");
    }

    /// <summary>A fight that does not end (another mod's long day): the band goes home 120 hours past its window with all its people, a hired one called off.</summary>
    private static void HoldGivesUp(X x)
    {
        const string id = "hold-gives-up";
        foreach (bool hired in new[] { false, true })
        {
            string who = hired ? "the hired band" : "the band";
            Stage(x.t);
            x.comp.lw_townThreats = null;
            WorldParty band = Launch(x, 150f);
            HireContract c = hired ? Hire(x, band) : null;
            Fight(x, 400);
            int battles = HistoryTotals.Battles, gaveUp = Sieges.StatAbandoned;
            Arrive(band);
            int last = band.siegeUntilTick + 120 * Hour;
            Sieges.Step(band, last - 1);
            Waits(id, band, 150f, battles, $"{who}, just before the end,");
            Sieges.Step(band, last);
            Expect(id, !band.Besieging && band.phase != PartyPhase.Outbound && Sieges.StatAbandoned == gaveUp + 1, $"{who} did not turn back after 120 hours");
            Expect(id, HistoryTotals.Battles == battles, $"{who} fought before it turned back");
            Near(id, who + "'s strength on the way home", band.strength, 150f, 0.01f);
            if (hired) Expect(id, c.phase == HirePhase.CalledOff && c.outcome == "LW_Hire_Why_TargetThreat", $"the contract ended as {c.phase} ({c.outcome})");
            band.kind.Worker.ArrivedHome(band);
            band.Destroy();
            Near(id, $"the garrison with {who} home again", x.from.garrison, 5000f, 0.01f);
        }
    }

    /// <summary>Whoever reads of a band at a held town reads when it storms: the march alert, the state in words, the message after a relief that failed, and the open matter of a hired band.</summary>
    private static void SiegeWords(X x)
    {
        const string id = "siege-words";
        Settlement town = x.from.Settlement;
        // The enemy of the colony marches on the town of the faction that is none, and the colony follows that town.
        Stage(x.from);
        x.t.garrison = 5000f;
        if (!Follows.Is(FollowKind.Town, town.ID))
        {
            if (!Follows.Toggle(FollowKind.Town, town.ID, town.Label)) throw new InvalidOperationException("no more towns can be followed");
            x.Undo(() => Follows.Toggle(FollowKind.Town, town.ID, town.Label));
        }
        TownThreat r = Plant(x.comp, x.from, TownThreatKind.Manhunters, Now - 24 * Hour, won: true);
        TownThreats.HourlyStep(x.comp, Now);
        r.endTick = Now + 1000 * Hour;
        Sieges.LastAlertText = null;
        if (Military.LaunchBand(x.comp, x.comp.StateFor(x.enemy), x.t, x.from, 150f).party is not { } band) throw new InvalidOperationException("no band could be launched");
        int travel = band.TicksToArrive(), hours = Mathf.CeilToInt((r.endTick - Now - travel) / (float)Hour);
        Expect(id, r.endTick - Now - travel > Sieges.WindowTicks(x.from), "the fight is no longer than the march and the window");
        Expect(id, Sieges.StormTick(band, Now) == r.endTick, "the marching band is not told to storm at the end of the fight");
        string alert = "LW_SiegeAlert_Window".Translate(hours.Named("HOURS")).Resolve(), marching = "LW_SiegeState_MarchingWindow".Translate(travel.ToStringTicksToPeriod().Named("ETA"), hours.Named("HOURS")).Resolve();
        Expect(id, Sieges.LastAlertText?.Contains(alert) == true, $"the alert does not say '{alert}': {Sieges.LastAlertText ?? "no alert"}");
        Expect(id, Sieges.StatePhrase(band, Now) == marching, $"the march is told as '{Sieges.StatePhrase(band, Now)}', not '{marching}'");

        Arrive(band);
        Expect(id, band.Besieging, "the band does not camp");
        float before = band.strength;
        Sieges.EndRelief(band, new IncidentContext { partyId = band.ID, generatedPower = 100f }, 90f, new List<Pawn>(), routed: false);
        Expect(id, band.Besieging && band.siegeUntilTick < r.endTick, "the band did not hold its camp");
        string holds = "LW_Siege_Holds".Translate(band.Faction.Name, town.Label, BandSize.Share(band.strength, before), (r.endTick - Now).ToStringTicksToPeriod()).Resolve();
        List<Message> live = AccessTools.StaticFieldRefAccess<List<Message>>(typeof(Messages), "liveMessages");
        foreach (string line in MessageLines.Split(holds))
            Expect(id, live.Any(m => m.text == line.StripTags()), $"after the relief no message says '{line}'");
        band.Destroy();
        x.comp.lw_townThreats = null;

        // A hired band camps only here: its open matter is no arrival any more.
        band = Launch(x, 150f);
        HireContract c = Hire(x, band);
        r = Fight(x, 60);
        Arrive(band);
        Matter row = OpenMatters.Build(Now, includeStock: false).Find(m => m.kind == MatterKind.Hire && m.sortId == c.id);
        if (row == null) throw new InvalidOperationException("the camped hire is no open matter");
        Expect(id, row.due == Sieges.StatePhrase(band, Now) && row.dueTick == r.endTick, $"the hire's matter says '{row.due}' for tick {row.dueTick}, not '{Sieges.StatePhrase(band, Now)}' for {r.endTick}");
    }

    // ---- The money of those who wait -----------------------------------------------------------------------------

    private static WorldParty Party(int id) => WorldParty.All.FirstOrDefault(p => p.ID == id && !p.Destroyed) ?? throw new InvalidOperationException($"party {id} is not on the map");

    /// <summary>The colony can send an envoy to the bands' faction, which says yes to all it is asked; both factions have silver. The silver the colony is given stays: nothing after this counts it.</summary>
    private static Map Court(X x, int goodwill)
    {
        Map home = PlayerDiplomacy.DeskHome();
        LivingWorldSettings set = LivingWorldMod.Stored;
        (bool hire, bool diplomacy, bool warfare) before = (set.hireWarBands, set.simulateDiplomacy, set.simulateWarfare);
        bool? outcome = PlayerDiplomacy.TestOutcome;
        float? range = HiredBands.TestRange;
        x.Undo(() => (set.hireWarBands, set.simulateDiplomacy, set.simulateWarfare, PlayerDiplomacy.TestOutcome, HiredBands.TestRange) = (before.hire, before.diplomacy, before.warfare, outcome, range));
        (set.hireWarBands, set.simulateDiplomacy, set.simulateWarfare, PlayerDiplomacy.TestOutcome, HiredBands.TestRange) = (true, true, true, true, 500f);
        foreach (Faction f in new[] { x.attacker, x.enemy })
        {
            FactionState fs = x.comp.StateFor(f);
            (float treasury, float weariness, int envoy) state = (fs.treasury, fs.warWeariness, fs.lastPlayerEnvoyTick);
            Grievance[] grudges = fs.grievances.Select(g => new Grievance { otherFactionId = g.otherFactionId, amount = g.amount, reason = g.reason, sinceTicks = g.sinceTicks }).ToArray();
            x.Undo(() =>
            {
                (fs.treasury, fs.warWeariness, fs.lastPlayerEnvoyTick) = state;
                fs.grievances.Clear();
                fs.grievances.AddRange(grudges);
            });
            (fs.treasury, fs.lastPlayerEnvoyTick) = (10000f, FactionState.Never);
        }
        FactionRelation ours = Faction.OfPlayer.RelationWith(x.attacker), theirs = x.attacker.RelationWith(Faction.OfPlayer);
        (int, FactionRelationKind, int, FactionRelationKind) relation = (ours.baseGoodwill, ours.kind, theirs.baseGoodwill, theirs.kind);
        x.Undo(() => (ours.baseGoodwill, ours.kind, theirs.baseGoodwill, theirs.kind) = relation);
        x.attacker.TryAffectGoodwillWith(Faction.OfPlayer, goodwill - x.attacker.PlayerGoodwill, canSendMessage: false, canSendHostilityLetter: false);
        x.from.garrison = 5000f; // the most men of all its towns
        return home;
    }

    /// <summary>The offer of the bands' faction against the town, paid for with silver on the ground; its envoy is on the way.</summary>
    private static HireContract Order(string id, X x, Map home, out WorldParty envoy)
    {
        HireOffer o = HiredBands.Offers(x.attacker, x.t.Settlement).FirstOrDefault();
        if (o.cannot != null || o.source != x.from.Settlement || o.payer != home) throw new InvalidOperationException($"no offer from the town: {o.cannot ?? o.source?.Label ?? "none"}");
        int need = o.price - Demands.ColonySilver(home);
        foreach (IntVec3 cell in GenRadial.RadialCellsAround(home.Center, 20, true))
        {
            if (need <= 0) break;
            if (!cell.InBounds(home) || !cell.Standable(home) || cell.Fogged(home) || cell.GetFirstItem(home) != null) continue;
            Thing silver = ThingMaker.MakeThing(ThingDefOf.Silver);
            silver.stackCount = Mathf.Min(need, silver.def.stackLimit);
            need -= silver.stackCount;
            GenSpawn.Spawn(silver, cell, home);
        }
        int purse = Demands.ColonySilver(home);
        HireContract c = HiredBands.Send(o) ?? throw new InvalidOperationException($"the offer for {o.price} silver was not sent, the colony has {purse}");
        envoy = Party(c.envoyId);
        Expect(id, c.quotedPrice > 0 && Demands.ColonySilver(home) == purse - c.quotedPrice && Mathf.RoundToInt(envoy.silver) == c.quotedPrice, $"the envoy carries {envoy.silver} of {c.quotedPrice}, the colony had {purse} and has {Demands.ColonySilver(home)}");
        return c;
    }

    /// <summary>The order was accepted and paid: its band, before the town that a threat fights at.</summary>
    private static WorldParty Marched(string id, X x, HireContract c, WorldParty envoy, int fight, out TownThreat r)
    {
        FactionState hirer = x.comp.StateFor(x.attacker);
        PlayerDiplomacy.Answer(envoy);
        Expect(id, c.phase == HirePhase.Marching && c.netFee == c.quotedPrice && Mathf.RoundToInt(envoy.silver) == 0, $"the answer left the contract {c.phase}, a fee of {c.netFee} of {c.quotedPrice} and {envoy.silver} with the envoy");
        Near(id, "the hirer's treasury with the fee", hirer.treasury, 10000f + c.quotedPrice, 0.01f);
        WorldParty band = Party(c.bandId);
        r = Fight(x, fight);
        int battles = HistoryTotals.Battles;
        Arrive(band);
        Sieges.Step(band, Mathf.Min(r.endTick, band.siegeUntilTick + 100 * Hour) - 1);
        Waits(id, band, c.sentStrength, battles, "paid for,");
        Expect(id, c.phase == HirePhase.Marching && !c.refunded, $"the contract of the waiting band is {c.phase}");
        Near(id, "the hirer's treasury while the band waits", hirer.treasury, 10000f + c.quotedPrice, 0.01f);
        return band;
    }

    /// <summary>A hire paid for: the fee is paid once, the band waits, storms after the fight and wins, and what it took and who is left come home, no more and no less.</summary>
    private static void HirePaid(X x)
    {
        const string id = "hire-paid";
        Map home = Court(x, goodwill: 20);
        HireContract c = Order(id, x, home, out WorldParty envoy);
        WorldParty band = Marched(id, x, c, envoy, 60, out TownThreat r);
        FactionState hirer = x.comp.StateFor(x.attacker), loser = x.comp.StateFor(x.enemy);
        x.t.garrison = 0f;
        int battles = HistoryTotals.Battles, purse = Demands.ColonySilver(home);
        float treasury = hirer.treasury, atHome = x.from.garrison, sent = band.strength;
        float[] town = (float[])x.t.stock.Clone(), stores = (float[])x.from.stock.Clone();
        EndThreat(x, r, band);
        Expect(id, HistoryTotals.Battles == battles + 1 && c is { completed: true, phase: HirePhase.Done, outcome: "Plundered" }, $"{HistoryTotals.Battles - battles} battles, the contract is {c.phase} ({c.outcome})");
        Expect(id, !band.Destroyed && band.phase == PartyPhase.Returning && band.strength > 0f && band.strength < sent, Invariant($"the band goes home as {band.phase} with {band.strength:F1} of {sent:F1}"));
        Near(id, "the loot", band.silver, 800f, 0.01f);
        Near(id, "the loser's treasury", loser.treasury, 9200f, 0.01f);
        Expect(id, band.cargo[LWDefOf.LW_Food.index] > 100f, "a town with 1000 food was plundered of nothing");
        for (int i = 0; i < town.Length; i++) Near(id, $"{Commodities.All[i].defName} taken", band.cargo[i], town[i] - x.t.stock[i], 0.5f);
        (float strength, float silver, float[] cargo) load = (band.strength, band.silver, (float[])band.cargo.Clone());
        band.kind.Worker.ArrivedHome(band);
        band.Destroy();
        Near(id, "the garrison with the band home again", x.from.garrison, atHome + load.strength, 0.01f);
        Near(id, "the treasury with the loot", hirer.treasury, treasury + load.silver, 0.01f);
        for (int i = 0; i < stores.Length; i++) Near(id, $"{Commodities.All[i].defName} brought home", x.from.stock[i], stores[i] + load.cargo[i], 0.01f);
        Expect(id, !c.refunded && Demands.ColonySilver(home) == purse, "silver came back for a hire that was served");
    }

    /// <summary>No room for a band when the envoy asks, at a town a threat fights at: no fee, no battle, and all the silver walks home.</summary>
    private static void HireNoRoom(X x)
    {
        const string id = "hire-no-room";
        Map home = Court(x, goodwill: 20);
        HireContract c = Order(id, x, home, out WorldParty envoy);
        int purse = Demands.ColonySilver(home), battles = HistoryTotals.Battles, bands = WorldParty.All.Count;
        Fight(x, 60);
        LivingWorldMod.Stored.maxParties = 0;
        PlayerDiplomacy.Answer(envoy);
        Expect(id, c.phase == HirePhase.Moot && c.outcome == "LW_Hire_Why_TargetThreat" && c.netFee == 0, $"the contract is {c.phase} ({c.outcome}) for a fee of {c.netFee}");
        Expect(id, HistoryTotals.Battles == battles && WorldParty.All.Count == bands, "a band fought or marched without room for one");
        Near(id, "the hirer's treasury", x.comp.StateFor(x.attacker).treasury, 10000f, 0.01f);
        Near(id, "the garrison at home", x.from.garrison, 5000f, 0.01f);
        PlayerDiplomacy.Notify_Home(envoy);
        Expect(id, Demands.ColonySilver(home) == purse + c.quotedPrice, $"{Demands.ColonySilver(home) - purse} silver came home, not {c.quotedPrice}");
    }

    /// <summary>All silver of the map, that in drop pods on the way down too.</summary>
    private static int SilverOf(Map map)
    {
        var all = new List<Thing>();
        ThingOwnerUtility.GetAllThingsRecursively(map, ThingRequest.ForDef(ThingDefOf.Silver), all);
        return all.Sum(s => s.stackCount);
    }

    /// <summary>A paid band that waits in vain goes home with all its people, and half the fee comes back once.</summary>
    private static void HireRefund(X x)
    {
        const string id = "hire-refund";
        Map home = Court(x, goodwill: 20);
        HireContract c = Order(id, x, home, out WorldParty envoy);
        WorldParty band = Marched(id, x, c, envoy, 400, out _);
        FactionState hirer = x.comp.StateFor(x.attacker);
        int silver = SilverOf(home), half = Mathf.RoundToInt(Tuning.T.hireRefundShare * c.netFee), refunds = HiredBands.StatRefunds, battles = HistoryTotals.Battles;
        int last = band.siegeUntilTick + 120 * Hour;
        Expect(id, half > 0, "the refund is nothing");
        Sieges.Step(band, last);
        void Once(string when)
        {
            Expect(id, c is { phase: HirePhase.CalledOff, outcome: "LW_Hire_Why_TargetThreat", refunded: true } && HiredBands.StatRefunds == refunds + 1, $"{when} the contract is {c.phase} ({c.outcome}) with {HiredBands.StatRefunds - refunds} refunds");
            Expect(id, SilverOf(home) == silver + half, $"{when} {SilverOf(home) - silver} silver came back, not {half}");
            Near(id, $"{when} the hirer's treasury", hirer.treasury, 10000f + c.netFee - half, 0.01f);
        }
        Once("after the wait");
        Sieges.Step(band, last + Hour);
        HiredBands.CallOff(c, "LW_Hire_Why_TargetThreat", refund: true);
        band.kind.Worker.ArrivedHome(band);
        band.Destroy();
        Once("with the band home");
        Near(id, "the garrison with the band home again", x.from.garrison, 5000f, 0.01f);
        Expect(id, HistoryTotals.Battles == battles, "a battle was fought");
    }

    /// <summary>An ally says yes to a call to arms, but the town it would march on is held and there is no room for a band: the war is on, nobody marches, nobody fights, and the letter says so.</summary>
    private static void CallNoRoom(X x)
    {
        const string id = "call-no-room";
        Map home = Court(x, goodwill: 100);
        if (x.attacker.PlayerRelationKind != FactionRelationKind.Ally || !PlayerDiplomacy.CallToArmsValid(x.attacker, x.enemy)) throw new InvalidOperationException("the faction could not be made an ally to call");
        CompSettlementLife target = x.comp.StateFor(x.enemy).settlements.Where(s => WorldParty.Owned(s.Settlement, x.enemy)).OrderBy(s => Find.WorldGrid.ApproxDistanceInTiles(home.Tile, s.Settlement.Tile)).First();
        WorldParty envoy = PlayerDiplomacy.Send(x.attacker, EnvoyMission.PlayerCallToArms, enemy: x.enemy) ?? throw new InvalidOperationException("the envoy was not sent");
        Stage(target);
        Plant(x.comp, target, TownThreatKind.Manhunters, Now - 24 * Hour, won: true).endTick = Now + 60 * Hour;
        TownThreats.HourlyStep(x.comp, Now);
        Expect(id, TownThreats.HoldsBattle(target.Settlement), "no threat holds the town the ally would march on");
        LivingWorldMod.Stored.maxParties = 0;
        float men = x.comp.StateFor(x.attacker).settlements.Sum(s => s.garrison), guards = target.garrison;
        int battles = HistoryTotals.Battles, parties = WorldParty.All.Count, letters = Find.LetterStack.LettersListForReading.Count;
        PlayerDiplomacy.Answer(envoy);
        Expect(id, HistoryTotals.Battles == battles && WorldParty.All.Count == parties, "the ally fought or marched without room for a band");
        Near(id, "the ally's men", x.comp.StateFor(x.attacker).settlements.Sum(s => s.garrison), men, 0.01f);
        Near(id, "the town's garrison", target.garrison, guards, 0.01f);
        string text = "LW_Dipl_CallYesNoArmyText".Translate(x.attacker.NameColored.Named("FACTION"), envoy.Destination.Label.Named("TOWN"), 0.Named("SILVER"), x.enemy.NameColored.Named("ENEMY"), target.Settlement.Label.Named("TARGET")).Resolve();
        var letter = Find.LetterStack.LettersListForReading.Skip(letters).OfType<ChoiceLetter>()
            .FirstOrDefault(l => l.relatedFaction == x.attacker && l.Text.Resolve().StripTags() == text.StripTags());
        Expect(id, letter != null, $"no letter says '{text}'");
        string label = "LW_Dipl_CallYesNoArmyLabel".Translate(x.attacker.Name).Resolve();
        Expect(id, letter?.Label.Resolve() == label && !label.Replace(x.attacker.Name, "").Contains("march"), $"expected '{label}', got '{letter?.Label.Resolve()}'");
        string record = x.comp.chronicle.entries.FindLast(e => e.def == LWChronicleDefOf.LW_PlayerCallToArms)?.text;
        // A faction or colony name can itself contain "march".
        string words = record?.Replace(x.attacker.Name, "").Replace(x.enemy.Name, "").Replace(Faction.OfPlayer.Name, "");
        Expect(id, words != null && !words.Contains("march"), $"the chronicle sends a band: '{record}'");
    }

    // ---- What keeps a threat away --------------------------------------------------------------------------------

    private static readonly TownThreatKind[] AllKinds = [TownThreatKind.Manhunters, TownThreatKind.Insects, TownThreatKind.Mechanoids];

    private static IncidentDef IncidentOf(TownThreatKind kind) => kind switch
    {
        TownThreatKind.Manhunters => IncidentDefOf.ManhunterPack,
        TownThreatKind.Insects => IncidentDefOf.Infestation,
        _ => IncidentDefOf.RaidEnemy,
    };

    private static string OpenGates() => string.Join("+", AllKinds.Where(TownThreats.GateOpen));

    /// <summary>The colony is days old in this plan: every kind may come from its first day, until the case ends.</summary>
    private static void FromDayOne(X x)
    {
        foreach (TownThreatKind kind in AllKinds)
        {
            IncidentDef def = IncidentOf(kind);
            int day = def.earliestDay;
            x.Undo(() => def.earliestDay = day);
            def.earliestDay = 0;
        }
        if (Faction.OfMechanoids?.def is { } mechanoids)
        {
            float raids = mechanoids.earliestRaidDays;
            x.Undo(() => mechanoids.earliestRaidDays = raids);
            mechanoids.earliestRaidDays = 0f;
        }
    }

    /// <summary>The faction is not in the world, until the case ends.</summary>
    private static void FactionField(X x, string field)
    {
        Traverse at = Traverse.Create(Find.FactionManager).Field(field);
        object was = at.GetValue();
        x.Undo(() => at.SetValue(was));
        at.SetValue(null);
    }

    private static void Gates(X x)
    {
        const string id = "gates", all = "Manhunters+Insects+Mechanoids";
        FromDayOne(x);
        Expect(id, OpenGates() == all, $"with every gate open only {OpenGates()} may come");

        void Closed(string what, Action close, Action open, string left)
        {
            close();
            string found = OpenGates();
            open();
            Expect(id, found == left, $"{what}: '{found}' may come, not '{left}'");
            Expect(id, OpenGates() == all, $"{what}: the gate did not open again");
        }

        string Without(TownThreatKind kind) => string.Join("+", AllKinds.Where(k => k != kind));

        Difficulty difficulty = Find.Storyteller.difficulty;
        bool big = difficulty.allowBigThreats, traps = difficulty.allowTraps;
        x.Undo(() => (difficulty.allowBigThreats, difficulty.allowTraps) = (big, traps));
        Closed("no big threats", () => difficulty.allowBigThreats = false, () => difficulty.allowBigThreats = big, "");
        var parts = Traverse.Create(Find.Scenario).Field("parts").GetValue<List<ScenPart>>();
        foreach (TownThreatKind kind in AllKinds)
        {
            IncidentDef def = IncidentOf(kind);
            var (chance, royalty, disabled) = (def.baseChance, def.baseChanceWithRoyalty, def.disabledWhen);
            var part = new ScenPart_DisableIncident();
            Traverse.Create(part).Field("incident").SetValue(def);
            x.Undo(() =>
            {
                (def.baseChance, def.baseChanceWithRoyalty, def.disabledWhen) = (chance, royalty, disabled);
                parts.Remove(part);
            });
            string left = Without(kind);
            Closed($"{def.defName} with chance 0", () => (def.baseChance, def.baseChanceWithRoyalty) = (0f, 0f), () => (def.baseChance, def.baseChanceWithRoyalty) = (chance, royalty), left);
            Closed($"{def.defName} off by the difficulty", () =>
            {
                def.disabledWhen = new DifficultyConditionConfig { trapsDisabled = true };
                difficulty.allowTraps = false;
            }, () =>
            {
                def.disabledWhen = disabled;
                difficulty.allowTraps = traps;
            }, left);
            Closed($"{def.defName} not before day 9999", () => def.earliestDay = 9999, () => def.earliestDay = 0, left);
            Closed($"{def.defName} off by the scenario", () => parts.Add(part), () => parts.Remove(part), left);
        }
        foreach ((TownThreatKind kind, string field) in new[] { (TownThreatKind.Insects, "ofInsects"), (TownThreatKind.Mechanoids, "ofMechanoids") })
        {
            Traverse at = Traverse.Create(Find.FactionManager).Field(field);
            Faction f = at.GetValue<Faction>();
            bool asleep = f.deactivated;
            x.Undo(() =>
            {
                f.deactivated = asleep;
                at.SetValue(f);
            });
            Closed($"{kind} asleep", () => f.deactivated = true, () => f.deactivated = asleep, Without(kind));
            Closed($"{kind} not in the world", () => at.SetValue(null), () => at.SetValue(f), Without(kind));
        }
        FactionDef mechanoids = Faction.OfMechanoids.def;
        Closed("no mechanoid raids before day 9999", () => mechanoids.earliestRaidDays = 9999f, () => mechanoids.earliestRaidDays = 0f, Without(TownThreatKind.Mechanoids));
    }

    private static void BlockedCase(X x)
    {
        const string id = "blocked";
        LivingWorldSettings s0 = LivingWorldMod.Stored;
        var was = (s0.simulateEconomy, s0.simulateDiplomacy, s0.allowConquest, s0.silentTowns);
        x.Undo(() => (s0.simulateEconomy, s0.simulateDiplomacy, s0.allowConquest, s0.silentTowns) = was);
        (s0.simulateEconomy, s0.simulateDiplomacy, s0.allowConquest, s0.silentTowns) = (true, true, true, true); // what a sickness and an uprising need
        string Why() => TownThreats.BlockedWhy(x.comp, x.t, Later, TownThreats.MarchedOn());

        Expect(id, Why() == null, $"a quiet town is blocked: {Why()}");
        x.t.lastThreatTicks = Later - 60 * Day + 1;
        Expect(id, Why() == "rest", $"59 days after a threat: '{Why()}'");
        x.t.lastThreatTicks = Later - 60 * Day;
        Expect(id, Why() == null, $"60 days after a threat: '{Why()}'");
        x.t.lastThreatTicks = -1;

        (x.t.sickKind, x.t.sickSince) = (SickKind.Plague, SimClock.Now);
        Expect(id, Why() == "sick", $"a sick town: '{Why()}'");
        x.t.sickKind = SickKind.None;

        WorldParty band = Launch(x, 150f);
        Expect(id, Why() == "war", $"a band on the way: '{Why()}'");
        Arrive(band);
        Expect(id, band.Besieging && Why() == "war", $"a band before the walls: '{Why()}'");
        band.Destroy();
        Expect(id, Why() == null, $"the band is gone: '{Why()}'");

        (x.t.originalFactionId, x.t.risingUntil) = (x.attacker.loadID, SimClock.Now + Day);
        Expect(id, Rising.Backed(x.t) && Why() == "uprising", $"a town in an uprising: '{Why()}'");
        x.t.risingUntil = -1;

        // The map is the case "map". A quest's tag stays on the town for good and counts only while the quest is live.
        Settlement s = x.t.Settlement;
        List<string> tags = s.questTags;
        x.Undo(() => s.questTags = tags);
        Quest quest = Quest.MakeRaw();
        quest.root = DefDatabase<QuestScriptDef>.GetNamed("TradeRequest");
        quest.SetInitiallyAccepted();
        Find.QuestManager.Add(quest);
        x.Undo(() =>
        {
            if (Find.QuestManager.Contains(quest)) Find.QuestManager.Remove(quest);
        });
        s.questTags = [.. tags ?? [], $"Quest{quest.id}.settlement"];
        Expect(id, Why() == "quest", $"a town of a quest: '{Why()}'");
        Find.QuestManager.Remove(quest);
        Expect(id, Why() == null, $"a town of a quest that is gone: '{Why()}'");
        s.questTags = tags;
        Expect(id, Why() == null, $"with everything over: '{Why()}'");
    }

    /// <summary>The daily step on the live world with insects only: they come out of a warm hill, and neither out of flat land nor in a cold below -17 degrees.</summary>
    private static void Land(X x)
    {
        const string id = "land";
        LivingWorldTuningDef t = Tuning.T;
        FromDayOne(x);
        (t.threatManhunterChance, t.threatInsectChance, t.threatMechanoidChance) = (0f, 100f, 0f);
        (t.threatNearChance, t.threatNearRange) = (0f, -1f); // every town is far, and every town's roll hits
        x.comp.threatClockStartTick = Now;
        x.Undo(() => Find.World.tileTemperatures.ClearCaches());
        foreach (CompSettlementLife life in x.comp.activeSettlements)
        {
            Tile land = life.Settlement.Tile.Tile;
            (Hilliness hills, float warmth) = (land.hilliness, land.temperature);
            x.Undo(() => (land.hilliness, land.temperature) = (hills, warmth));
            land.hilliness = Hilliness.Flat;
        }
        PlanetTile at = x.t.Settlement.Tile;

        void Try(string what, Hilliness hills, float warmth, bool comes)
        {
            (at.Tile.hilliness, at.Tile.temperature) = (hills, warmth);
            Find.World.tileTemperatures.ClearCaches();
            Expect(id, Find.World.tileTemperatures.GetOutdoorTemp(at) < -17f == (warmth < 0f), $"{what}: it is {Find.World.tileTemperatures.GetOutdoorTemp(at):F0} degrees there");
            x.comp.lw_townThreats = null;
            x.t.lastThreatTicks = -1;
            x.refused.Clear();
            TownThreats.DailyStep(x.comp, 1f, Later);
            string came = x.comp.lw_townThreats == null ? "nothing" : string.Join(", ", x.comp.lw_townThreats.Select(r => $"{r.kind} at {TownThreats.Town(r.townId).Settlement.Label}"));
            Expect(id, x.refused.Count == 0 && (comes ? x.comp.lw_townThreats is { Count: 1 } list && list[0].townId == x.t.parent.ID : x.comp.lw_townThreats == null), $"{what}: {came} (refused: {string.Join(", ", x.refused)})");
        }

        Try("a warm hill", Hilliness.LargeHills, 40f, true);
        Try("warm flat land", Hilliness.Flat, 40f, false);
        Try("a cold hill", Hilliness.LargeHills, -120f, false);
        Try("the warm hill again", Hilliness.LargeHills, 40f, true);
    }

    // ---- The rolls -----------------------------------------------------------------------------------------------

    private static (ulong state, int stack) RandState()
    {
        Traverse rand = Traverse.Create(typeof(Rand));
        return (rand.Property("StateCompressed").GetValue<ulong>(), rand.Field("stateStack").GetValue<Stack<ulong>>().Count);
    }

    /// <summary>The daily step of the live game with the chances turned up or off: what starts, what is refused and why, and never a move of the game's random numbers.</summary>
    private static void RollsCase(X x)
    {
        const string id = "rolls";
        LivingWorldTuningDef t = Tuning.T;
        FromDayOne(x);
        (t.threatManhunterChance, t.threatInsectChance, t.threatMechanoidChance) = (0.001f, 0.001f, 0.001f);
        t.threatNearRange = 5000f; // every town is near
        x.comp.threatClockStartTick = Now;

        int DayStep(string what, int day, float chance)
        {
            t.threatNearChance = chance;
            x.refused.Clear();
            (ulong, int) before = RandState();
            int started = TownThreats.StatStarted;
            TownThreats.DailyStep(x.comp, 1f, Later + day * Day);
            Expect(id, RandState() == before, $"{what}: the game's random numbers moved");
            return TownThreats.StatStarted - started;
        }

        Expect(id, DayStep("a miss", 0, 0f) == 0 && x.refused.Count == 0, "a chance of 0 started or refused something");

        int near = TownThreats.StatStartedNear;
        int hits = 0;
        for (; hits < 20 && (x.comp.lw_townThreats?.Count ?? 0) < 3; hits++)
        {
            int started = DayStep("a hit", hits, 1f);
            // The game may have no animal for the land that was picked: the roll is lost, and counted.
            Expect(id, started == 1 || started == 0 && x.refused.Count == 1 && x.refused[0] == "maker", $"day {hits} started {started} threats (refused: {string.Join(", ", x.refused)})");
        }
        if (x.comp.lw_townThreats is not { Count: 3 }) throw new InvalidOperationException($"{x.comp.lw_townThreats?.Count ?? 0} threats are open after {hits} days of hits, not 3");
        Expect(id, TownThreats.StatStartedNear == near + 3, "the threats of the neighbourhood's roll do not count as near");
        Expect(id, x.comp.lw_townThreats.Select(r => r.townId).Distinct().Count() == 3, "one town has two threats");
        Expect(id, x.comp.lw_townThreats.All(r => TownThreats.Town(r.townId).lastThreatTicks == r.startTick), "a town does not know the day of its threat");
        Expect(id, DayStep("a hit with three open", hits, 1f) == 0 && x.refused.Contains("cap"), $"a fourth threat started (refused: {string.Join(", ", x.refused)})");

        x.comp.lw_townThreats = null;
        TownThreats.TestMaker = _ => false;
        Expect(id, DayStep("a refusal", 21, 1f) == 0 && x.refused.Contains("maker") && x.comp.lw_townThreats == null, "a maker's refusal started a threat or was not counted");
        TownThreats.TestMaker = _ =>
        {
            Rand.PushState(5); // what a broken maker of another mod could leave behind is the game's own trouble; its draws are not
            Rand.PopState();
            float unused = Rand.Value;
            throw new InvalidOperationException("the test's own exception, " + unused);
        };
        Expect(id, DayStep("an exception", 22, 1f) == 0 && x.refused.Contains("maker") && x.comp.lw_townThreats == null, "an exception in a maker started a threat or was not counted");
        TownThreats.TestMaker = null;

        t.threatNearRange = -1f; // every town is far, and every town's roll hits
        t.threatManhunterChance = 100f;
        Expect(id, DayStep("far hits", 23, 0f) == 2 && x.refused.Contains("cap"), $"{x.comp.lw_townThreats?.Count ?? 0} far threats are open, not 2");

        x.comp.lw_townThreats = null;
        x.comp.threatClockStartTick = Later - 15 * Day + 1;
        Expect(id, DayStep("the free days", 0, 1f) == 0 && x.refused.Count == 0, "a threat came in the first 15 days");
        x.comp.threatClockStartTick = -1;
        Expect(id, DayStep("the first day", 0, 1f) == 0 && x.comp.threatClockStartTick == Later, "the first day of the mod does not start the clock");

        // The switch. The clock is not even started while it is off.
        x.comp.threatClockStartTick = -1;
        Fight(x, 24, won: false);
        LivingWorldMod.Stored.townThreats = false;
        t.threatNearChance = 1f;
        int before = TownThreats.StatStarted;
        TownThreats.DailyStep(x.comp, 1f);
        Expect(id, TownThreats.StatStarted == before && x.comp.threatClockStartTick == -1, "the day was not skipped with the switch off");
        Expect(id, !TownThreats.HoldsBattle(x.t.Settlement), "a fight holds a battle with the switch off");
        float garrison = x.t.garrison;
        TownThreats.HourlyStep(x.comp, Now + 12 * Hour);
        Expect(id, x.comp.lw_townThreats == null && x.ended == "off", $"with the switch off an open threat ended as '{x.ended}'");
        Near(id, "the garrison with the switch off", x.t.garrison, garrison, 0.001f);

        LivingWorldMod.Stored.townThreats = true;
        Plant(x.comp, x.t, TownThreatKind.Manhunters, Now, won: false);
        TownThreats.Notify_PreparedForRemoval(x.comp);
        Expect(id, x.comp.lw_townThreats == null, "a threat is left after the mod was prepared for its removal");
    }

    /// <summary>The slider in a running game: the next day's roll follows it, nothing under way ends or comes back, and no day is rolled again.</summary>
    private static void FrequencyCase(X x)
    {
        const string id = "frequency";
        LivingWorldTuningDef t = Tuning.T;
        LivingWorldSettings s0 = LivingWorldMod.Stored;
        // Rest and room at each step; the steps to 1x are the tuning's own numbers.
        foreach (var (often, rest, open) in new (float, int, int)[] { (0.5f, 60, 3), (1f, 60, 3), (1.5f, 40, 3), (2f, 30, 3), (2.5f, 24, 4), (3f, 20, 4), (3.5f, 17, 4), (4f, 15, 4) })
            Expect(id, TownThreats.RestDays(often) == rest && TownThreats.MaxOpen(often) == open, Invariant($"at {often}x a town rests {TownThreats.RestDays(often)} days and {TownThreats.MaxOpen(often)} threats may be open, not {rest} and {open}"));
        Expect(id, AllKinds.All(k => TownThreats.TuningOf(k) is { } kind && kind.warnHours + kind.fightHours < TownThreats.RestDays(LivingWorldSettings.TownThreatFrequencyMax) * 24f), "a town may rest less long than a threat lasts");

        FromDayOne(x);
        x.comp.threatClockStartTick = Now;
        t.threatNearRange = 5000f; // every town is near
        t.threatNearChance = 0.25f; // at 4x every day hits
        TownThreats.TestMaker = kind => kind == TownThreatKind.Mechanoids; // the one maker that needs no animal and no warmth
        (t.threatManhunterChance, t.threatInsectChance, t.threatMechanoidChance) = (0f, 0f, 0.0002f);

        int Open() => x.comp.lw_townThreats?.Count ?? 0;
        int DayStep(int day)
        {
            x.refused.Clear();
            int before = TownThreats.StatStarted;
            TownThreats.DailyStep(x.comp, 1f, Later + day * Day);
            return TownThreats.StatStarted - before;
        }

        // The hits of 1x are hits at 4x too, so a day that misses at 1x and hits at 4x shows which number it was rolled with.
        int miss = -1;
        for (int day = 0; day < 40 && miss < 0; day++)
            if (DayStep(day) == 0 && x.refused.Count == 0) miss = day;
            else x.comp.lw_townThreats = null;
        if (miss < 0) throw new InvalidOperationException("no day of 40 missed at a chance of a quarter");
        s0.townThreatFrequency = 4f;
        for (int h = 1; h < 24; h++) TownThreats.HourlyStep(x.comp, Later + miss * Day + h * Hour);
        Expect(id, Open() == 0, "the slider rolled a day again");
        foreach (CompSettlementLife s in x.comp.activeSettlements) s.lastThreatTicks = -1;
        for (int k = 1; k <= 4; k++)
            Expect(id, DayStep(miss + k) == 1 && Open() == k, $"day {k} at 4x: {Open()} open (refused: {string.Join(", ", x.refused)})");
        Expect(id, DayStep(miss + 5) == 0 && x.refused.Contains("cap") && Open() == 4, $"a fifth threat at 4x: {Open()} open (refused: {string.Join(", ", x.refused)})");

        // Back to 1x with four open: they go on, though only three may start there.
        List<int> under = x.comp.lw_townThreats.Select(r => r.id).ToList();
        s0.townThreatFrequency = 1f;
        t.threatNearChance = 1f;
        x.ended = null;
        TownThreats.HourlyStep(x.comp, x.comp.lw_townThreats.Min(r => r.startTick) + Hour);
        Expect(id, DayStep(miss + 5) == 0 && x.refused.Contains("cap"), "a threat started at 1x above the most that may be open");
        Expect(id, x.ended == null && under.SequenceEqual(x.comp.lw_townThreats.Select(r => r.id)), $"after the slider {Open()} of 4 threats are open, the last ended as '{x.ended}'");
        x.comp.lw_townThreats = null;

        // The rest follows the slider both ways.
        string Why() => TownThreats.BlockedWhy(x.comp, x.t, Later, TownThreats.MarchedOn());
        foreach (var (often, ago, why) in new (float, int, string)[] { (4f, 15 * Day - 1, "rest"), (4f, 15 * Day, null), (1f, 15 * Day, "rest"), (0.5f, 60 * Day - 1, "rest"), (0.5f, 60 * Day, null) })
        {
            (s0.townThreatFrequency, x.t.lastThreatTicks) = (often, Later - ago);
            Expect(id, Why() == why, Invariant($"at {often}x {ago / (float)Day:F2} days after a threat: '{Why()}', not '{why}'"));
        }

        // Off and on again, moved in between: nothing comes back.
        x.t.lastThreatTicks = -1;
        Plant(x.comp, x.t, TownThreatKind.Mechanoids, Now, won: false);
        s0.townThreats = false;
        TownThreats.HourlyStep(x.comp, Now + Hour);
        (s0.townThreats, s0.townThreatFrequency) = (true, 4f);
        TownThreats.HourlyStep(x.comp, Now + 2 * Hour);
        Expect(id, Open() == 0 && x.ended == "off", $"after off and on at 4x {Open()} threats are open, the last ended as '{x.ended}'");
    }

    /// <summary>The game's own makers at up to 60 towns for every kind, and what a day costs.</summary>
    private static void Makers(X x)
    {
        const string id = "makers";
        List<CompSettlementLife> towns = x.comp.activeSettlements;
        int step = Mathf.Max(1, towns.Count / 60);
        foreach (TownThreatKind kind in AllKinds)
        {
            int asked = 0, sent = 0;
            var animals = new HashSet<string>();
            (ulong, int) before = RandState();
            for (int i = 0; i < towns.Count; i += step)
            {
                asked++;
                if (TownThreats.Start(x.comp, towns[i], kind, Now + i * Hour, near: false) is not { } r) continue;
                sent++;
                if (r.animal != null) animals.Add(r.animal);
            }
            Expect(id, RandState() == before, $"{kind}: the game's random numbers moved");
            Expect(id, sent > 0, $"{kind}: the game had nothing to send to any of {asked} towns");
            Log.Message($"{T}makers {kind}: sent {sent} of {asked}{(animals.Count > 0 ? $", {animals.Count} kinds of animals" : "")}");
            x.comp.lw_townThreats = null;
        }

        // A day whose dice hit nothing costs next to nothing; one with a hit is measured apart. The first 200 days only warm the code up.
        bool big = Environment.GetEnvironmentVariable("LIVINGWORLD_THREATS_WORLD") == "big", hit = false;
        x.comp.threatClockStartTick = Now;
        TownThreats.TestMaker = _ => false; // nothing starts, everything is looked up
        TownThreats.TestRefused = (_, _) => hit = true;
        double quiet = 0, busy = 0;
        int quietDays = 0, busyDays = 0;
        for (int day = 0; day < 1200; day++)
        {
            hit = false;
            long began = System.Diagnostics.Stopwatch.GetTimestamp();
            TownThreats.DailyStep(x.comp, 1f, Later + day * Day);
            double ms = System.Diagnostics.Stopwatch.GetElapsedTime(began).TotalMilliseconds;
            if (day < 200) continue;
            if (hit) (busy, busyDays) = (busy + ms, busyDays + 1);
            else (quiet, quietDays) = (quiet + ms, quietDays + 1);
        }
        Log.Message(Invariant($"{T}cost at {towns.Count} towns: {quiet / Mathf.Max(1, quietDays):F4} ms on each of {quietDays} ordinary days (limit 0.1), {busy / Mathf.Max(1, busyDays):F4} ms on each of {busyDays} days with a hit"));
        Expect(id, quietDays > 100 && busyDays > 0, $"{quietDays} ordinary days and {busyDays} with a hit are too few to measure");
        Expect(id, quiet <= 0.1 * quietDays, Invariant($"an ordinary day costs {quiet / quietDays:F4} ms at {towns.Count} towns, over 0.1"));
        Expect(id, !big || towns.Count >= 800, $"the big world has only {towns.Count} towns");
    }

    /// <summary>The census books every loss when it happens: a town that changes hands in the middle of its fight, a year that turns there, and a fight that is not over.</summary>
    private static void CensusCase(X x)
    {
        const string id = "census";
        Settlement town = x.t.Settlement;
        const int warn = 36, taken = warn + 6, turn = warn + 12, last = warn + 18;
        Dictionary<int, float> first = null;
        ThreatCensus.Account account = null;
        account = new ThreatCensus.Account(Now + turn * Hour - GenDate.TicksPerYear, () => first = new Dictionary<int, float>(account.lost));
        float told = 0f;
        TownThreats.TestPeopleLost = (life, loss, now) =>
        {
            told += loss;
            account.Lost(life, loss, now);
        };
        Plant(x.comp, x.t, TownThreatKind.Mechanoids, Now, won: false);
        var people = new float[last + 1];
        float base2 = 0f;
        for (int h = 0; h <= last; h++)
        {
            if (h == taken + 1)
            {
                town.SetFaction(x.attacker);
                x.Undo(() => town.SetFaction(x.enemy));
            }
            if (h == turn) base2 = x.comp.activeSettlements.Where(s => s.Settlement.Faction == x.attacker).Sum(s => s.population);
            TownThreats.HourlyStep(x.comp, Now + h * Hour);
            people[h] = x.t.population;
        }
        Expect(id, x.comp.lw_townThreats is { Count: 1 }, "the fight is over");
        Expect(id, people[last] < 200f && account.year == 1 && first != null, Invariant($"{people[last]:F1} people are left, the account is in year {account.year + 1}"));
        int old = x.enemy.loadID, taker = x.attacker.loadID;
        Near(id, "all losses told", told, 200f - people[last], 0.01f);
        Near(id, "the first owner's losses in the first year", first.GetValueOrDefault(old), 200f - people[taken], 0.01f);
        Near(id, "the second owner's losses in the first year", first.GetValueOrDefault(taker), people[taken] - people[turn - 1], 0.01f);
        Near(id, "the second owner's losses in the second year", account.lost.GetValueOrDefault(taker), people[turn - 1] - people[last], 0.01f);
        Near(id, "the first owner's losses in the second year", account.lost.GetValueOrDefault(old), 0f, 0f);
        Near(id, "the second owner's people when the second year began", account.people.GetValueOrDefault(taker), base2, 0.05f);
        Expect(id, account.towns.GetValueOrDefault(taker) == x.comp.activeSettlements.Count(s => s.Settlement.Faction == x.attacker), $"the second owner has {account.towns.GetValueOrDefault(taker)} towns in the account");
        account.towns[taker] = 2;
        Near(id, "the most of a faction with two towns", account.Most().share, account.lost.GetValueOrDefault(taker) / base2, 0.001f);
        account.towns[taker] = 1;
        Near(id, "the most when only a faction of one town lost people", account.Most().share, 0f, 0f);
        Expect(id, float.Parse(ThreatCensus.Percent(0.050003f), System.Globalization.CultureInfo.InvariantCulture) > 5f, $"a share of 5.0003 % is told as {ThreatCensus.Percent(0.050003f)}");
    }

    // ---- The halfway save ----------------------------------------------------------------------------------------

    private sealed class Saved
    {
        internal TownThreat record;
        internal float population, garrison, food;
        /// <summary>The town at the end of a game that was not saved.</summary>
        internal float endPopulation, endGarrison, endFood, endProsperity, endScar;
        internal string end;
    }

    private static readonly List<Saved> saved = new List<Saved>();
    private static int savedAt;
    private static bool reloadChecked;

    /// <summary>One threat in its warning, one in the middle of its fight and one two hours before its end: played to the end first, then set up again the same for the save.</summary>
    private static void PlantForSave()
    {
        LivingWorldComponent comp = LivingWorldComponent.Instance;
        savedAt = Now;
        HashSet<int> marched = TownThreats.MarchedOn();
        List<CompSettlementLife> towns = comp.activeSettlements.Where(s => TownThreats.BlockedWhy(comp, s, Now, marched) == null).Take(3).ToList();
        if (towns.Count < 3)
        {
            problems.Add("save: fewer than three towns are free for a threat");
            return;
        }
        foreach (CompSettlementLife life in towns) Stage(life);
        (TownThreatKind kind, int hoursAgo)[] open = [(TownThreatKind.Manhunters, 10), (TownThreatKind.Mechanoids, 36 + 12), (TownThreatKind.Insects, 48 + 70)];
        var before = towns.Select(s => new TownState(s)).ToList();
        for (int i = 0; i < 3; i++) Plant(comp, towns[i], open[i].kind, Now - open[i].hoursAgo * Hour, won: i == 0);
        List<TownThreat> records = comp.lw_townThreats;
        (int id, int town, TownThreatKind kind, string animal, int start, int fight, int end)[] first = records.Select(r => (r.id, r.townId, r.kind, r.animal, r.startTick, r.fightTick, r.endTick)).ToArray();

        // What happened before the save, hour by hour from the oldest sign.
        void Past()
        {
            for (int h = 118; h >= 0; h--)
                TownThreats.HourlyStep(comp, savedAt - h * Hour);
        }

        var ends = new Dictionary<int, string>();
        TownThreats.TestEnded = (r, _, why) => ends[r.townId] = why;
        Past();
        Drive(comp, savedAt + Hour);
        TownThreats.TestEnded = null;
        foreach (CompSettlementLife life in towns)
            saved.Add(new Saved
            {
                endPopulation = life.population, endGarrison = life.garrison, endFood = life.Stock(LWDefOf.LW_Food), endProsperity = life.prosperity, endScar = life.Scar(),
                end = ends.TryGetValue(life.parent.ID),
            });

        for (int i = 0; i < 3; i++) before[i].Restore();
        comp.lw_townThreats = first.Select(f => new TownThreat { id = f.id, townId = f.town, kind = f.kind, animal = f.animal, startTick = f.start, fightTick = f.fight, endTick = f.end }).ToList();
        comp.lw_townThreats[1].told = true;
        for (int i = 0; i < 3; i++) towns[i].lastThreatTicks = first[i].start;
        Past();
        if (comp.lw_townThreats is not { Count: 3 })
        {
            problems.Add($"save: {comp.lw_townThreats?.Count ?? 0} threats are open before the save, not 3");
            return;
        }
        for (int i = 0; i < 3; i++)
        {
            saved[i].record = comp.lw_townThreats[i];
            (saved[i].population, saved[i].garrison, saved[i].food) = (towns[i].population, towns[i].garrison, towns[i].Stock(LWDefOf.LW_Food));
            Log.Message($"{T}save: {saved[i].record.kind} at {towns[i].Settlement.Label} in the {saved[i].record.phase}");
        }
    }

    private static string Fields(TownThreat r) =>
        Invariant($"{r.id} {r.townId} {r.kind} {r.animal} {r.phase} {r.startTick} {r.fightTick} {r.endTick} {r.told} {r.attack:F2} {r.defence:F2} {r.attackRoll:F4} {r.defenceRoll:F4} {r.garrison:F2} {r.losePeople:F2} {r.loseGarrison:F2} {r.loseFood:F2} {r.tookPeople:F2} {r.tookGarrison:F2} {r.tookFood:F2}");

    private static void CheckReload()
    {
        const string id = "reload";
        reloadChecked = true;
        LivingWorldComponent comp = LivingWorldComponent.Instance;
        if (saved.Count != 3 || saved.Any(s => s.record == null)) return; // reported before the save
        if (comp.lw_townThreats is not { Count: 3 } list)
        {
            problems.Add($"{id}: {comp.lw_townThreats?.Count ?? 0} threats came back, not 3");
            comp.lw_townThreats = null;
            return;
        }
        var towns = new List<CompSettlementLife>();
        for (int i = 0; i < 3; i++)
        {
            Expect(id, Fields(list[i]) == Fields(saved[i].record), $"saved [{Fields(saved[i].record)}], loaded [{Fields(list[i])}]");
            CompSettlementLife life = TownThreats.Town(list[i].townId);
            towns.Add(life);
            Expect(id, life.lastThreatTicks == list[i].startTick, "a town forgot the day of its threat");
            Near(id, $"the people of town {i}", life.population, saved[i].population, 0.05f);
            Near(id, $"the garrison of town {i}", life.garrison, saved[i].garrison, 0.05f);
            Near(id, $"the food of town {i}", life.Stock(LWDefOf.LW_Food), saved[i].food, 0.05f);
        }
        var ends = new Dictionary<int, string>();
        TownThreats.TestEnded = (r, _, why) => ends[r.townId] = why;
        try
        {
            Drive(comp, savedAt + Hour);
        }
        catch (InvalidOperationException e)
        {
            problems.Add($"{id}: {e.Message}");
        }
        TownThreats.TestEnded = null;
        comp.lw_townThreats = null;
        for (int i = 0; i < 3; i++)
        {
            string end = ends.TryGetValue(towns[i].parent.ID);
            Expect(id, end == saved[i].end, $"town {i} ended as '{end}', without the save as '{saved[i].end}'");
            Near(id, $"the people of town {i} at the end", towns[i].population, saved[i].endPopulation, 1f);
            Near(id, $"the garrison of town {i} at the end", towns[i].garrison, saved[i].endGarrison, 1f);
            Near(id, $"the food of town {i} at the end", towns[i].Stock(LWDefOf.LW_Food), saved[i].endFood, 1f);
            Near(id, $"the prosperity of town {i} at the end", towns[i].prosperity, saved[i].endProsperity, 0.01f);
            Near(id, $"the scar of town {i} at the end", towns[i].Scar(), saved[i].endScar, 0.01f);
        }
        Log.Message($"{T}reload: three threats compared and played to their end");
    }
}
