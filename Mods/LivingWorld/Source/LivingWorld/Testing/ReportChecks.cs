using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace LivingWorld.Testing;

/// <summary>The report file for bug reports (<see cref="ReportFile"/>), in the plan "settings": what it holds, what it must never hold, and the button's two ways out.</summary>
internal static class ReportChecks
{
    private static readonly Regex AnyPath = new Regex(@"[A-Za-z]:[\\/]|[\\/](home|Users|root)[\\/]", RegexOptions.IgnoreCase);

    private static string Text(string key) => key.Translate().Resolve();

    internal static List<string> Problems()
    {
        var bad = new List<string>();
        void Expect(bool ok, string message) { if (!ok) bad.Add(message); }
        LivingWorldComponent comp = LivingWorldComponent.Instance;
        Pawn colonist = Find.CurrentMap?.mapPawns.FreeColonistsSpawned.FirstOrDefault();
        Settlement home = Find.WorldObjects.Settlements.FirstOrDefault(s => s.Faction is { IsPlayer: true });
        if (comp == null || colonist?.Name == null || home == null)
        {
            bad.Add("no world, colonist or colony to report on");
            return bad;
        }
        Contents(comp, Expect);
        Lines(colonist.Name.ToStringShort, home, comp, Expect);
        string folder = Path.Combine(GenFilePaths.SaveDataFolderPath, "LivingWorld", "ReportChecks");
        if (Directory.Exists(folder)) Directory.Delete(folder, true);
        try
        {
            Files(folder, comp, Expect);
            Button(folder, Expect);
        }
        finally
        {
            if (Directory.Exists(folder)) Directory.Delete(folder, true);
        }
        return bad;
    }

    private static void Contents(LivingWorldComponent comp, Action<bool, string> expect)
    {
        LivingWorldSettings settings = LivingWorldMod.Stored;
        (int days, int overlay) = (settings.digestDays, settings.overlayModeRaw);
        int repairs = HookGuard.RuinStays.repairs, captives = HookGuard.CaptiveRoll.repairs, raids = HookGuard.RaidLord.repairs;
        string text, menu;
        const string Staged = "ruin expedition entry: Zorblax";
        string commodity = settings.overlayCommodity;
        try
        {
            settings.overlayCommodity = @"C:\Users\Zorblax\Saves\Lakeview.rws";
            settings.digestDays = 9;
            settings.overlayModeRaw = (int)WorldOverlayMode.Trade;
            HookGuard.RuinStays.repairs = 2;
            HookGuard.CaptiveRoll.repairs = 4;
            HookGuard.RaidLord.repairs = 5;
            LivingWorldComponent.Faults["the daily step staged failed"] = 3;
            LWLog.Warning(Staged);
            text = ReportFile.Build(comp);
            menu = ReportFile.Build(null);
        }
        finally
        {
            (settings.digestDays, settings.overlayModeRaw) = (days, overlay);
            settings.overlayCommodity = commodity;
            (HookGuard.RuinStays.repairs, HookGuard.CaptiveRoll.repairs, HookGuard.RaidLord.repairs) = (repairs, captives, raids);
            LivingWorldComponent.Faults.Remove("the daily step staged failed");
        }
        foreach (string key in new[] { "Versions", "Mods", "Settings", "World", "Hooks", "Faults", "Errors" })
            foreach (string report in new[] { text, menu })
                expect(report.Contains("== " + Text("LW_Report_" + key) + " =="), "a report has no part " + key);
        expect(!text.Contains(Text("LW_Report_Unreadable")) && !menu.Contains(Text("LW_Report_Unreadable")), "a part could not be read: " + text);
        string version = LoadedModManager.GetMod<LivingWorldMod>().Content.ModMetaData.ModVersion;
        expect(!version.NullOrEmpty() && text.Contains(Text("LW_Report_Mod") + ": " + version), "the version of the mod is missing");
        expect(text.Contains(Text("LW_Report_Game") + ": " + VersionControl.CurrentVersionStringWithRev), "the version of the game is missing");
        foreach (ModMetaData mod in ModsConfig.ActiveModsInLoadOrder)
        {
            expect(mod.HadIncorrectlyFormattedPackageId || text.Contains(mod.PackageId), "the mod list misses " + mod.PackageId);
            if (mod.Official && !mod.IsCoreMod)
                expect(text.Split('\n').Any(l => l.StartsWith(Text("LW_Report_Expansions"), StringComparison.Ordinal) && l.Contains(mod.PackageId)), "the expansions miss " + mod.Name);
        }
        string fresh = " (" + Text("LW_Report_Default") + ": ";
        expect(text.Contains("digestDays: 9" + fresh + "5)"), "a changed setting is missing");
        expect(text.Contains("overlayModeRaw: Trade" + fresh + "Borders)"), "a changed choice is missing or a bare number");
        expect(!settings.armsTrade || !text.Contains("armsTrade: "), "a setting at its default is listed");
        foreach (var (key, value) in new (string, int)[]
                 {
                     ("WorldAge", ReportFile.WorldDays(comp)), ("ColonyAge", GenDate.DaysPassedSinceSettle), ("Towns", comp.activeSettlements.Count),
                     ("Groups", WorldParty.All.Count), ("Entries", comp.chronicle.Count),
                 })
        {
            string label = Text("LW_Report_" + key) + ": ";
            expect(text.Contains(label + value + Environment.NewLine), $"the world part does not say {label}{value}");
            expect(!menu.Contains(label), "the main menu's report tells of a world: " + label);
        }
        expect(text.Contains(Text("LW_Report_Peoples") + ": ") && text.Contains("Simulation time per day in milliseconds, newest last: "), "the people or daily simulation times are missing");
        expect(menu.Contains(Text("LW_Report_NoGame")) && !text.Contains(Text("LW_Report_NoGame")), "the main menu's report does not say that no game is running, or the colony's does");
        bool past = comp.chronicle.entries.Any(e => e.defName == "LW_StoryBegins");
        expect(!past || ReportFile.WorldDays(comp) >= GenDate.DaysPassed + GenDate.DaysPerYear, "the age of the world leaves out its history");
        foreach ((string hook, int times) in new[] { (HookGuard.RuinStays.Name, 2), (HookGuard.CaptiveRoll.Name, 4), (HookGuard.RaidLord.Name, 5) })
            expect(text.Contains(hook + ": " + times), "a hook that was put back is missing: " + hook);
        expect(text.Contains("the daily step staged failed: 3"), "a part that failed is missing");
        expect(text.Contains(Text("LW_Report_Warning") + ": [LivingWorld] ruin expedition entry"), "a warning of the log is missing");
        foreach (string report in new[] { text, menu })
        {
            expect(!report.Contains("Zorblax") && !AnyPath.IsMatch(report) && !report.Contains(GenFilePaths.SaveDataFolderPath), "a report holds a path: " + AnyPath.Match(report).Value);
            expect(report == ReportFile.MaskUser(report, Environment.UserName), "a report holds the user name");
        }

        // A part that breaks says so, and nothing comes out of it.
        var broken = new StringBuilder();
        ReportFile.Part(broken, "LW_Report_Hooks", _ => throw new InvalidOperationException("staged by the report check"));
        expect(broken.ToString().Contains(Text("LW_Report_Unreadable") + ": InvalidOperationException"), "a broken part does not say so");

        var costs = new List<double>();
        for (int i = 1; i <= ReportFile.MaxCosts + 3; i++) ReportFile.KeepCost(costs, i);
        expect(costs.Count == ReportFile.MaxCosts && costs[0] == 4 && costs[^1] == ReportFile.MaxCosts + 3, "the last daily costs are not kept: " + string.Join(",", costs));
    }

    /// <summary>What a line of the log may bring into the file.</summary>
    private static void Lines(string pawn, Settlement home, LivingWorldComponent comp, Action<bool, string> expect)
    {
        List<string> names = ReportFile.NamesInGame(comp);
        string colony = home.Name, user = Environment.UserName;
        expect(names.Contains(pawn) && names.Contains(colony), "the names of the colonist or the colony are not known");
        string Report(string text, LogMessageType type = LogMessageType.Warning) =>
            string.Join("\n", ReportFile.Errors(new List<LogMessage> { new LogMessage(type, text, null) }).Select(line => ReportFile.Clean(line, names)));

        string own = Report("[LivingWorld] ruin expedition entry: System.InvalidOperationException: Zorblax\n ---> System.NullReferenceException: Zorblax\n"
            + "   at LivingWorld.ReportFile.Build() in C:\\Users\\Zorblax\\Bridge.cs:line 3\n   at Verse.TickManager.DoSingleTick()", LogMessageType.Error);
        expect(own.Contains("ruin expedition entry / InvalidOperationException / NullReferenceException") && !own.Contains("Zorblax")
            && own.Contains("at LivingWorld.ReportFile.Build") && own.Contains("at Verse.TickManager.DoSingleTick"), "missing diagnostics: " + own);
        string known = Report($"[LivingWorld] staged: {pawn} of {colony}, played by {user.ToUpperInvariant()}, is gone");
        expect(!known.Contains("staged") && !known.Contains("is gone"), "free text stays: " + known);
        names.Clear();
        string menu = Report("[LivingWorld] ruin expedition entry: Ada from Lakeview could not read Saves\\Private\\run.rws\n  at Mira.Loader.Run()\nMira.PrivateException: Ada");
        expect(menu.EndsWith("[LivingWorld] ruin expedition entry", StringComparison.Ordinal), "private menu text stays: " + menu);
        expect(ReportFile.PackageId(@"local.Saves\Private") == "?" && ReportFile.PackageId("local.patch") == "local.patch", "unsafe package id");
        expect(ReportFile.MaskUser("urekd.livingworld, urekd.livingworld_steam, urekd.livingworld.patch, urekd.other, UrekD", "urekd")
            == "urekd.livingworld, urekd.livingworld_steam, <name>.livingworld.patch, <name>.other, <name>", "our own mod's ID is masked or a user name is not");
        foreach (string version in new[] { "0.16.0", "0.16.0-rc10", "0.16.0-rc10+b57a85ef" })
            expect(ReportFile.Version(version) == version, "the report hides the version " + version);
        expect(ReportFile.Version("0.16.0 by Zorblax") == "?" && ReportFile.Version(null) == "?", "the report shows a version that is none");
        names.Add("ReportFile");
        expect(!Report("[LivingWorld] x\n at LivingWorld.ReportFile.Build()").Contains("ReportFile"), "unmasked frame");

        expect(Report("Some other mod failed", LogMessageType.Error).Length == 0, "an error that does not name this mod is listed");
        expect(Report("[LivingWorld] history: 30 years", LogMessageType.Message).Length == 0, "a plain message is listed");
        List<LogMessage> many = Enumerable.Range(1, ReportFile.MaxErrors + 5).Select(i => new LogMessage(LogMessageType.Warning, "[LivingWorld] staged number " + i, null)).ToList();
        List<string> last = ReportFile.Errors(many);
        expect(last.Count == ReportFile.MaxErrors && !last[^1].Contains("number"), $"{last.Count} lines of the log, the last one: {last.LastOrDefault()}");
    }

    private static void Files(string folder, LivingWorldComponent comp, Action<bool, string> expect)
    {
        string first = ReportFile.Write(folder, comp), before = File.ReadAllText(first), second = ReportFile.Write(folder, comp);
        expect(first != second && File.ReadAllText(first) == before && Directory.GetFiles(folder).Length == 2, "a second report breaks the first");
        foreach (string path in new[] { first, second })
            expect(File.ReadAllText(path).Contains("== " + Text("LW_Report_Errors") + " =="), "a written file is not whole: " + Path.GetFileName(path));
    }

    /// <summary>The button without opening a folder shows the selectable file name. A write failure logs one line and gives a message.</summary>
    private static void Button(string folder, Action<bool, string> expect)
    {
        var live = AccessTools.StaticFieldRefAccess<List<Message>>(typeof(Messages), "liveMessages");
        List<Message> old = live.ToList();
        int archived = Find.Archive.ArchivablesListForReading.Count;
        string[] files = Directory.GetFiles(folder);
        ReportFile.PathWindow window = null;
        int Failures() => Log.Messages.Where(m => m.text.Contains("the report could not be written")).Sum(m => m.repeats);
        try
        {
            live.Clear();
            ReportFile.WriteAndShow(folder, open: false);
            string[] now = Directory.GetFiles(folder);
            window = Find.WindowStack.WindowOfType<ReportFile.PathWindow>();
            expect(now.Length == files.Length + 1 && window?.file == Path.GetFullPath(now.Except(files).Single()), "the button did not show the full new file path");
            expect(!live.Any(m => m.text.Contains(folder)) && !Text("LW_Report_Done").Contains("{FILE}"), "the report path is still in a single-line message");

            live.Clear();
            int failures = Failures();
            ReportFile.WriteAndShow(now[0], open: false); // a file stands where the folder should be
            expect(Failures() == failures + 1, $"a failure wrote {Failures() - failures} lines to the log, want 1");
            string sentence = Text("LW_Report_Failed");
            expect(live.Any(m => sentence.StartsWith(m.text, StringComparison.Ordinal)), "a failure does not tell the player");
            expect(Find.Archive.ArchivablesListForReading.Count == archived, "a message of the report is kept in the save");
        }
        finally
        {
            live.Clear();
            live.AddRange(old);
            window?.Close(doCloseSound: false);
        }
    }

    /// <summary>At the end of the run, after days in play.</summary>
    internal static List<string> AfterDays()
    {
        var bad = new List<string>();
        LivingWorldComponent comp = LivingWorldComponent.Instance;
        if (comp.recentDailyMs.Count == 0 || comp.recentDailyMs[^1] != comp.lastDailyMs)
            bad.Add($"the last day cost {comp.lastDailyMs} ms, the report knows {string.Join(", ", comp.recentDailyMs)}");
        else if (!ReportFile.Build(comp).Contains(Text("LW_Report_Cost") + ": " + comp.recentDailyMs[0].ToString("F1", System.Globalization.CultureInfo.InvariantCulture)))
            bad.Add("the report does not tell what the last days cost");
        return bad;
    }
}
