using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using HarmonyLib;
using RimWorld.Planet;
using Verse;

namespace LivingWorld.Testing;

internal static partial class UpgradeChecks
{
    private const int Never = -1073741824;
    private static Dictionary<string, string> input, beforeSave;
    private static int expectedStarts, generated, stories, firstTicks, comparisons, saves;
    private static bool observeTick, loadedAgain, writePending, legacyNoLetterKey;
    private static int inputTick, resumeTick;

    private static void RegisterHistory(bool named)
    {
        if (named)
        {
            // The input file is authoritative. Never treat a missing copy as a new game.
            LivingWorldMod.Stored.historyYears = 2;
            ReadHistory(XDocument.Load(GenFilePaths.FilePathForSavedGame(AutoTest.LoadSaveName)).Root.Element("game"));
        }
        else
            legacyNoLetterKey = NoFirstRunKey(SavedComponent(AutoTest.LoadSaveName));
        var h = new Harmony("urekd.livingworld.test.history.load");
        h.Patch(AccessTools.Method(typeof(WorldHistory), nameof(WorldHistory.Generate)),
            prefix: new HarmonyMethod(typeof(UpgradeChecks), nameof(Generating)));
        // Both public Record overloads forward to the internal core (never to each other), so one postfix sees every record once; a bare
        // GetMethod is ambiguous between the overloads.
        foreach (var m in typeof(ChronicleLog).GetMethods().Where(m => m.Name == nameof(ChronicleLog.Record) && !m.IsStatic))
            h.Patch(m, postfix: new HarmonyMethod(typeof(UpgradeChecks), nameof(Story)));
        h.Patch(AccessTools.Method(typeof(LivingWorldComponent), nameof(LivingWorldComponent.WorldComponentTick)),
            prefix: new HarmonyMethod(typeof(UpgradeChecks), nameof(Entering)),
            postfix: new HarmonyMethod(typeof(UpgradeChecks), nameof(Leaving)));
        AutoTest.OnBegin.Insert(0, () =>
        {
            CompareHistory("input", input, inputTick);
            Case("paused", generated == 0 && stories == 0, $"save={AutoTest.LoadSaveName} expected starts={expectedStarts}");
            observeTick = true;
        });
        AutoTest.BeforeSave.Add(() =>
        {
            saves++;
            CheckStarts("before-save");
            beforeSave = HistorySnapshot();
            var c = LivingWorldComponent.Instance;
            writePending = !c.roadState.migrateClaims || c.pendingSplits.Count != 0;
            resumeTick = Find.TickManager.TicksGame;
        });
        AutoTest.AfterReload.Insert(0, () =>
        {
            CompareHistory("reload", beforeSave, resumeTick);
            var xml = XDocument.Load(GenFilePaths.FilePathForSavedGame("LivingWorldAutotest"));
            var saved = xml.Root.Element("game").Element("world").Element("components").Elements("li")
                .Single(x => (string)x.Attribute("Class") == typeof(LivingWorldComponent).FullName);
            Case("pending-list", (saved.Element("lw_pendingSplits") != null) == writePending,
                $"expected present={writePending}, pending={beforeSave["pending"]}");
            loadedAgain = observeTick = true;
            CheckStarts("paused-reload");
        });
        AutoTest.Checks.Add(() =>
        {
            int loads = saves + 1; // the input, and every save of the run again: with 20 days the upgrade plan saves twice
            Case("history-coverage", comparisons == loads && firstTicks == loads && loadedAgain && !observeTick,
                $"comparisons={comparisons} first ticks={firstTicks} ({loads} and {loads} expected).{(comparisons == loads && firstTicks < loads ? " No first-entry and first-exit line after the reload means the runtime lost this test's own hook on WorldComponentTick (it happens on the L40): the save is not at fault, run this case again. With both lines there the component really did not tick" : "")}");
            CheckStarts("end");
            // Assert the first-run letter only at the end of the run: generation can finish after the first tick.
            Case("first-run-letter-end", !legacyNoLetterKey || !LivingWorldComponent.Instance.firstRunLetterSent,
                $"legacy={legacyNoLetterKey} sent={LivingWorldComponent.Instance.firstRunLetterSent}");
            return named ? problems : Array.Empty<string>();
        });
    }

    private static void Generating(int years)
    {
        generated++;
        if (AutoTest.Plan == "history-start" && years != 2) Fail("generation", $"generated {years} instead of 2");
    }

    private static void Story(ChronicleEntry __result)
    {
        if (__result?.defName == "LW_StoryBegins") stories++;
    }

    private static void Entering(LivingWorldComponent __instance)
    {
        if (!observeTick) return;
        int tick = loadedAgain ? resumeTick : inputTick;
        Case("first-entry", Find.TickManager.TicksGame == tick + 1 && __instance.historyDone == (loadedAgain || input["done"] == "True"),
            $"tick={Find.TickManager.TicksGame} done={__instance.historyDone} after reload={loadedAgain}");
    }

    private static void Leaving()
    {
        if (!observeTick) return;
        observeTick = false;
        firstTicks++;
        CheckStarts("first-exit");
        // A loaded save without the first-run key must never receive the letter, even when its history runs here.
        Case("first-run-letter", !legacyNoLetterKey || !LivingWorldComponent.Instance.firstRunLetterSent,
            $"legacy={legacyNoLetterKey} sent={LivingWorldComponent.Instance.firstRunLetterSent}");
    }

    private static XElement SavedComponent(string save)
    {
        XElement game = XDocument.Load(GenFilePaths.FilePathForSavedGame(save)).Root.Element("game");
        return game.Element("world").Element("components").Elements("li")
            .SingleOrDefault(x => (string)x.Attribute("Class") == typeof(LivingWorldComponent).FullName);
    }

    private static bool NoFirstRunKey(XElement c) => c == null || c.Element("lw_firstRunLetterSent") == null;

    private static void CheckStarts(string when)
    {
        bool done = LivingWorldComponent.Instance.historyDone;
        Case("history-" + when, generated == expectedStarts && stories == expectedStarts && done,
            $"done={done} generated={generated} beginnings={stories} wanted={expectedStarts}");
    }

    // Defaults are the released XML contract, independent of candidate Scribe lookups.
    private static void ReadHistory(XElement game)
    {
        XElement world = game.Element("world");
        var c = world.Element("components").Elements("li").SingleOrDefault(e => (string)e.Attribute("Class") == typeof(LivingWorldComponent).FullName);
        inputTick = (int?)game.Element("tickManager")?.Element("ticksGame") ?? 0;
        bool done = c == null || string.Equals((string)c.Element("historyDone"), "True", StringComparison.OrdinalIgnoreCase);
        int daily = (int?)c?.Element("lastDailyTick") ?? -1;
        legacyNoLetterKey = NoFirstRunKey(c);
        expectedStarts = !done && daily < 0 && inputTick < 60000 && LivingWorldMod.Stored.historyYears > 0 ? 1 : 0;
        var road = c?.Element("roadState");
        bool prepared = string.Equals((string)c?.Element("preparedForRemoval"), "True", StringComparison.OrdinalIgnoreCase);
        input = new()
        {
            ["legacyClaims"] = (prepared && road != null && c.Element("lw_pendingSplits") == null).ToString(),
            ["done"] = done.ToString(), ["daily"] = daily.ToString(),
            ["gates"] = $"{(int?)c?.Element("lastRebellion") ?? Never}/{(int?)c?.Element("lastRenewal") ?? Never}",
            ["check"] = $"{(int?)road?.Element("lastCheck") ?? Never}",
            ["pending"] = prepared ? "" : string.Join(",", Rows(c, "lw_pendingSplits").Select(x => (int)x))
        };
        foreach (var x in Rows(c, "factionStates"))
            input.Add($"ruler/{(int?)x.Element("factionId") ?? -1}", $"{(int?)x.Element("rulerAgeAnchor") ?? Never}/{(int?)x.Element("rulerRoll") ?? Never}");
        foreach (var x in Rows(world.Element("worldObjects"), "worldObjects").Where(x => x.Elements().Any(y => y.Name.LocalName is
            "lw_initialized" or "lw_founded" or "lw_occupiedSince" or "lw_sackedTicks")))
            input.Add($"town/{(int?)x.Element("ID") ?? 0}", $"{(int?)x.Element("lw_founded") ?? -1}/{(int?)x.Element("lw_occupiedSince") ?? -1}/{(int?)x.Element("lw_sackedTicks") ?? Never}");
        foreach (var x in Rows(c, "wars")) input.Add(Key("war", x), $"{Value(x, "start")}/{Value(x, "end")}");
        foreach (var x in Rows(c?.Element("chronicle"), "entries")) input.Add(Key("entry", x), Value(x, "t").ToString());
        foreach (var x in Rows(c, "legends")) input.Add(Key("legend", x), $"{Value(x, "year")}/{Value(x, "day")}");
        foreach (var x in Rows(road, "routes")) input.Add(Key("route", x), $"{(int?)x.Element("blockedSince") ?? Never}");
        var map = road?.Element("backoff");
        var keys = Rows(map, "keys").ToList();
        var values = Rows(map, "values").ToList();
        if (keys.Count != values.Count) throw new InvalidDataException("invalid backoff pairs");
        for (int i = 0; i < keys.Count; i++) input.Add($"backoff/{(long)keys[i]}", ((int)values[i]).ToString());

        // An absent component and a completed history both resolve to done, but exercise different paths.
        if (AutoTest.NamedHistory)
        {
            string flag = c == null ? "absent" : ((string)c.Element("historyDone") ?? "missing").ToLowerInvariant();
            int beginnings = Rows(c?.Element("chronicle"), "entries").Count(x => (string)x.Element("def") == "LW_StoryBegins");
            int oldestTown = Rows(world.Element("worldObjects"), "worldObjects")
                .Select(x => (int?)x.Element("lw_founded") ?? -1).DefaultIfEmpty().Min();
            Log.Message($"[LivingWorld:test] HL6b tick={inputTick} flag={flag} daily={c?.Element("lastDailyTick")?.Value ?? "missing"} beginnings={beginnings} oldestTown={oldestTown}");
        }

        static IEnumerable<XElement> Rows(XElement x, string name) => x?.Element(name)?.Elements("li") ?? Enumerable.Empty<XElement>();
        static int Value(XElement x, string name) => (int?)x.Element(name) ?? 0;
        static string Key(string kind, XElement x) => $"{kind}/{Value(x, "id")}";
    }

    private static Dictionary<string, string> HistorySnapshot()
    {
        var c = LivingWorldComponent.Instance;
        var d = new Dictionary<string, string>
        {
            ["legacyClaims"] = c.roadState.migrateClaims.ToString(),
            ["done"] = c.historyDone.ToString(), ["daily"] = c.lastDailyTick.ToString(),
            ["gates"] = $"{c.lastRebellionTick}/{c.lastRenewalTick}", ["check"] = c.roadState.lastCheckTick.ToString(),
            ["pending"] = string.Join(",", c.pendingSplits)
        };
        foreach (var f in c.factionStates) d.Add($"ruler/{f.factionId}", $"{f.rulerAgeAnchorTick}/{f.rulerRollTick}");
        foreach (var t in Find.WorldObjects.AllWorldObjects.OfType<Settlement>())
            if (t.GetComponent<CompSettlementLife>() is { } s && (s.initialized || s.foundedTicks != -1 || s.occupiedSinceTicks != -1 || s.sackedTicks != Never))
                d.Add($"town/{t.ID}", $"{s.foundedTicks}/{s.occupiedSinceTicks}/{s.sackedTicks}");
        foreach (var w in c.wars) d.Add($"war/{w.id}", $"{w.startTicks}/{w.endTicks}");
        foreach (var e in c.chronicle.entries) d.Add($"entry/{e.id}", e.ticksAbs.ToString());
        foreach (var l in c.legends) d.Add($"legend/{l.id}", $"{l.year}/{l.day}");
        foreach (var r in c.roadState.routes) d.Add($"route/{r.id}", r.blockedSince.ToString());
        foreach (var b in c.roadState.backoff) d.Add($"backoff/{b.Key}", b.Value.ToString());
        return d;
    }

    private static void CompareHistory(string when, Dictionary<string, string> expected, int tick)
    {
        var actual = HistorySnapshot();
        var diff = expected.Keys.Union(actual.Keys).Where(k => expected.GetValueOrDefault(k) != actual.GetValueOrDefault(k))
            .Select(k => $"{k} {expected.GetValueOrDefault(k)}->{actual.GetValueOrDefault(k)}").Take(6).ToArray();
        string counts = string.Join(" ", actual.Keys.Where(k => k.Contains('/')).GroupBy(k => k.Split('/')[0]).Select(g => $"{g.Key}={g.Count()}"));
        Case("history-" + when, diff.Length == 0 && Find.TickManager.Paused && Find.TickManager.TicksGame == tick,
            $"tick={Find.TickManager.TicksGame}/{tick} done={actual["done"]} gates={actual["gates"]} {counts} {string.Join(", ", diff)}");
        comparisons++;
    }
}
