using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace LivingWorld.Testing;

internal static partial class HistoryLimitChecks
{
    private static int starts, requested, yearsLogged, expected, beginnings, stepCalls, ready, policies, reloads;
    private static int entered, landed, days, partyAdds, deliveries, gameBase, absBase, arrivals, rebellion, renewal;
    private static bool inDay, generating;
    private static SimClock.State clock;
    private static (ulong state, string stack) random;
    private static (string parties, string letters, string queued) objects;
    private static HistorySettingsScope settings;
    private static string Mode => Environment.GetEnvironmentVariable("LIVINGWORLD_HL_CASE") ?? "off";
    private static int StoredYears => Mode == "zero" ? 0 : 501;
    private static readonly Census rise = new(), gap = new(), attempts = new(), arrived = new(), splits = new();

    private sealed class Census
    {
        private int first = -1, count;
        internal void Add(int delta = 1)
        {
            if (delta <= 0) return;
            if (count == 0) first = days;
            count += delta;
        }
        public override string ToString() => count == 0 ? "unobserved" : $"{count}@day{first}";
    }

    private static void HookSteps(Harmony hooks) =>
        hooks.Patch(AccessTools.Method(typeof(LivingWorldComponent), nameof(LivingWorldComponent.DailyStep)),
            prefix: new HarmonyMethod(typeof(HistoryLimitChecks), nameof(Step)));

    private static void Step()
    {
        if (AutoTest.Plan == "history-limit" || generating) stepCalls++;
        if (stepDelayMs > 0) System.Threading.Thread.Sleep(stepDelayMs);
    }

    private static void ObserveStart()
    {
        var hooks = new Harmony("urekd.livingworld.test.history");
        void Watch(Type type, string method, string callback, Type[] args = null) =>
            hooks.Patch(AccessTools.Method(type, method, args), postfix: new HarmonyMethod(typeof(HistoryLimitChecks), callback));
        bool fresh = AutoTest.Plan == "history-start";
        if (fresh)
        {
            Expect(Mode is "on" or "off" or "zero", $"unknown history-start mode {Mode}");
            expected = Mode switch { "on" => 501, "zero" => 0, _ => 100 };
            AutoTest.OnWorldReady.Add(_ => { ready++; CheckInput("world ready"); });
            var single = AccessTools.Method(typeof(LivingWorldComponent), "StartHistory", new[] { typeof(int) });
            var live = AccessTools.Method(typeof(LivingWorldComponent), "StartHistory", new[] { typeof(int), typeof(bool) });
            Expect(single != null && live != null && single != live, "the StartHistory overloads do not resolve distinctly");
            hooks.Patch(single, prefix: new HarmonyMethod(typeof(HistoryLimitChecks), nameof(Policy)));
        }
        else
        {
            string target = Environment.GetEnvironmentVariable("LIVINGWORLD_HISTORY_YEARS") ?? "300";
            Expect(int.TryParse(target, out expected) && expected is >= 1 and <= 550, $"invalid history target {target}");
            HookSteps(hooks);
            Watch(typeof(Rebellion), nameof(Rebellion.CanRise), nameof(Rise));
            Watch(typeof(Renewal), nameof(Renewal.GapOpen), nameof(Gap));
            Watch(typeof(WorldObjectsHolder), nameof(WorldObjectsHolder.Add), nameof(Added));
            Watch(typeof(LetterStack), nameof(LetterStack.ReceiveLetter), nameof(Delivered),
                new[] { typeof(Letter), typeof(string), typeof(int), typeof(bool) });
        }
        // Both public Record overloads (the restored v0.3.1 nine-argument form and the v0.4 form with ticksAbs) forward to the
        // internal core, never to each other, so a postfix on each counts every public record once. A bare GetMethod("Record")
        // is ambiguous since the overload was restored and threw in this plan's startup.
        foreach (var m in typeof(ChronicleLog).GetMethods().Where(m => m.Name == nameof(ChronicleLog.Record) && !m.IsStatic))
            hooks.Patch(m, postfix: new HarmonyMethod(typeof(HistoryLimitChecks), nameof(Recorded)));
        // v0.4 ships WorldHistory.GenerateChunked (StartHistory calls it; Generate is only the no-pump fallback), so
        // observe Begin - the one entry both drivers call, exactly once per start on either path - not Generate alone.
        hooks.Patch(AccessTools.Method(typeof(WorldHistory), "Begin"),
            postfix: new HarmonyMethod(typeof(HistoryLimitChecks), nameof(Generated)));
        Watch(typeof(WorldChecks), nameof(WorldChecks.LogYear), nameof(Year));
        AutoTest.AfterReload.Add(() => reloads++);
        AutoTest.Checks.Add(() =>
        {
            var c = LivingWorldComponent.Instance;
            int runs = expected == 0 ? 0 : 1;
            Log.Message($"[LivingWorld:test] history start expected={expected} starts={starts} requested={requested} years={yearsLogged} beginnings={beginnings} reloads={reloads}");
            Expect(c.historyDone && starts == runs && beginnings == runs && reloads == 1 &&
                c.chronicle.entries.Count(e => e.defName == "LW_StoryBegins") == runs, "wrong generation or story count after reload");
            Expect(requested == expected && yearsLogged == expected && WorldHistory.LastYearsUsed == (runs == 0 ? -1 : expected), "wrong history length");
            if (fresh)
            {
                Expect(ready == 1 && policies == 1 && settings != null, "missing world-ready or policy check");
                CheckInput("reload");
                Expect(settings?.ReadYears() == StoredYears, "effective length overwrote disk");
            }
            else
                Expect(entered == 1 && landed == 1 && days == expected * 60 && stepCalls == days && !generating && !inDay,
                    $"HL7 boundaries {entered}/{landed} days={days} steps={stepCalls}");
            return problems;
        });
    }

    internal static void PrepareStart()
    {
        settings = new HistorySettingsScope();
        Prefs.DevMode = Mode == "on";
        LivingWorldMod.Stored.historyYears = StoredYears;
        Prefs.Save();
        var prefs = DirectXmlLoader.ItemFromXmlFile<PrefsData>(GenFilePaths.PrefsFilePath);
        Expect(prefs != null && prefs.devMode == (Mode == "on"), "history-start prefs round trip");
        settings.Mod.WriteSettings();
        int disk = settings.ReadYears();
        Expect(disk == StoredYears, $"history-start disk {disk}, expected {StoredYears}");
        LivingWorldMod.Stored.historyYears = StoredYears;
    }

    internal static void RestoreStart() => settings?.Dispose();
    private static void Policy() { policies++; CheckInput("StartHistory"); }
    private static void CheckInput(string when) => Expect(Prefs.DevMode == (Mode == "on") &&
        LivingWorldMod.Stored.historyYears == StoredYears, $"history-start inputs changed at {when}");
    private static void Generated(int years) { starts++; requested = years; }
    private static void Recorded(ChronicleEntry __result) { if (__result?.defName == "LW_StoryBegins") beginnings++; }
    private static void Year(int year)
    {
        Expect(year == yearsLogged && SimClock.InHistory, $"out-of-order year {year} at {yearsLogged}");
        yearsLogged++;
    }
    private static void Rise(bool __result) { if (generating && __result) rise.Add(); }
    private static void Gap(bool __result) { if (generating && __result) gap.Add(); }
    private static void Added(WorldObject __0) { if (generating && __0 is WorldParty) partyAdds++; }
    private static void Delivered() { if (generating) deliveries++; }

    private static (ulong, string) RandomState()
    {
        var rand = Traverse.Create(typeof(Rand));
        return (rand.Property("StateCompressed").GetValue<ulong>(), string.Join(",", rand.Field("stateStack").GetValue<Stack<ulong>>()));
    }

    private static (string, string, string) LiveObjects() => (
        string.Join(",", WorldParty.All.Select(p => p.ID)),
        string.Join(",", Find.LetterStack.LettersListForReading.Select(l => l.ID)),
        string.Join(",", Traverse.Create(Find.LetterStack).Field("letterQueue").GetValue<List<Letter>>().Select(l => l.ID)));

    internal static void ObserveBoundary(LivingWorldComponent comp, int years, bool completed)
    {
        Expect(years == expected && !SimClock.InHistory && generating == completed, $"HL7 boundary years={years} completed={completed}");
        if (!completed)
        {
            entered++;
            generating = true;
            (gameBase, absBase, clock, random, objects) = (SimClock.Now, SimClock.TicksAbs, SimClock.Save(), RandomState(), LiveObjects());
            (renewal, arrivals, rebellion) = (comp.lastRenewalTick, Renewal.StatArrivals, comp.rebellions);
            return;
        }
        landed++;
        generating = false;
        Expect(comp.historyDone && beginnings == 1 && SimClock.Save() == clock && SimClock.Now == gameBase &&
            SimClock.TicksAbs == absBase && random == RandomState(), "HL7 landing clock, beginning or RNG changed");
        Expect(objects == LiveObjects() && partyAdds == 0 && deliveries == 0, "HL7 live parties or letters during generation");
        Log.Message($"[LivingWorld:test] HL7 bases={gameBase}/{absBase} days={days} steps={stepCalls} parties+={partyAdds} letters+={deliveries} " +
            $"CanRise={rise} GapOpen={gap} attempts={attempts} arrivals={arrived} splits={splits}");
    }

    internal static void ObserveDay(LivingWorldComponent comp, int remaining, bool afterStep)
    {
        long offset = (days - expected * 60L) * 60000;
        if (!generating || inDay != afterStep || remaining != expected * 60 - days || !SimClock.InHistory ||
            SimClock.Now != gameBase + offset || SimClock.TicksAbs != absBase + offset || stepCalls != days + (afterStep ? 1 : 0))
            if (problems.Count < 20) Expect(false, $"HL7 day={days} remaining={remaining} after={afterStep} steps={stepCalls} clocks={SimClock.Now}/{SimClock.TicksAbs}");
        inDay = !afterStep;
        if (!afterStep) return;
        if (comp.lastRenewalTick != renewal) attempts.Add();
        arrived.Add(Renewal.StatArrivals - arrivals);
        splits.Add(comp.rebellions - rebellion);
        (renewal, arrivals, rebellion) = (comp.lastRenewalTick, Renewal.StatArrivals, comp.rebellions);
        days++;
    }
}
