using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using Verse;

namespace LivingWorld.Testing;

// v0.4 4.2 S1: the map detail selector — its settings round-trip and its reset. Reflection only for the new members
// (mapDetailRaw, mapDetail, MapDetailLevel, ResetMapDetail), as in SettingsChecks: the cases compile against a build
// without them and fail there, so the red run shows the missing feature, not a broken test. The cases never touch the
// player's own settings: every load and save works on a separate instance.
internal static class MapDetailSelectorChecks
{
    private const string Tag = "[LivingWorld:mapdetail] ";
    private static readonly List<string> failures = new();
    private static int passed;
    private static readonly FieldInfo Raw = AccessTools.Field(typeof(LivingWorldSettings), "mapDetailRaw");
    private static readonly PropertyInfo Detail = AccessTools.Property(typeof(LivingWorldSettings), "mapDetail");
    private static readonly MethodInfo Reset = AccessTools.Method(typeof(LivingWorldSettings), "ResetMapDetail");
    private static readonly Type Level = typeof(LivingWorldSettings).Assembly.GetType("LivingWorld.MapDetailLevel");

    internal static void Register()
    {
        if (AutoTest.Plan != "normal") return;
        AutoTest.OnBegin.Add(() => Case("absent-key", AbsentKey));
        AutoTest.OnBegin.Add(() => Case("round-trip", RoundTrip));
        AutoTest.OnBegin.Add(() => Case("reset", ResetOnly));
        AutoTest.Checks.Add(() =>
        {
            Log.Message(Tag + $"cases={passed}/3");
            if (passed != 3 && failures.Count == 0) failures.Add("map detail coverage incomplete");
            return failures;
        });
    }

    private static void Case(string name, Action run)
    {
        try
        {
            run();
            Log.Message($"{Tag}{name} PASS");
            passed++;
        }
        catch (Exception e)
        {
            failures.Add($"{name} {e.Message}");
            Log.Message($"{Tag}{name} FAIL {e.Message}");
        }
    }

    private static void Require(bool ok, string problem)
    {
        if (!ok) throw new InvalidOperationException(problem);
    }

    private static void RequireMembers()
    {
        Require(Raw != null, "the mapDetailRaw field is missing (the selector is not implemented)");
        Require(Detail != null, "the mapDetail property is missing (the selector is not implemented)");
        Require(Level != null, "the MapDetailLevel enum is missing (the selector is not implemented)");
        Require(Reset != null, "ResetMapDetail is missing (the reset is not wired)");
    }

    private static int RawOf(LivingWorldSettings s) => (int)Raw.GetValue(s);
    private static int DetailOf(LivingWorldSettings s) => Convert.ToInt32(Detail.GetValue(s));

    /// <summary>A file without the key (or with one outside the enum) loads as today's look, never a crash; the rest of the file still loads.</summary>
    private static void AbsentKey()
    {
        RequireMembers();
        Require(Enum.GetNames(Level).Length == 3, $"MapDetailLevel has {Enum.GetNames(Level).Length} levels, expected 3 (Current, Quiet, ColonyFocused)");
        using var dir = new TempDir();
        string file = Write(dir, "<simulateEconomy>False</simulateEconomy>");
        Load(file, out LivingWorldSettings missing);
        Require(missing != null, "the file did not load");
        Require(!missing.simulateEconomy, "the rest of the file did not load");
        Require(DetailOf(missing) == 0, $"a file without mapDetail loaded as {DetailOf(missing)}, expected 0 (Current)");
        foreach (int bad in new[] { -5, 3, 99 })
        {
            file = Write(dir, $"<simulateEconomy>False</simulateEconomy><mapDetail>{bad}</mapDetail>");
            Load(file, out LivingWorldSettings s);
            Require(s != null && !s.simulateEconomy, $"mapDetail {bad}: the file did not load");
            Require(DetailOf(s) == 0, $"mapDetail {bad} loaded as {DetailOf(s)}, expected 0 (Current)");
        }
        Require(DetailOf(new LivingWorldSettings()) == 0, "a fresh settings object is not Current");
    }

    /// <summary>A saved value survives the Scribe round-trip, at every level.</summary>
    private static void RoundTrip()
    {
        RequireMembers();
        using var dir = new TempDir();
        foreach (int level in new[] { 0, 1, 2 })
        {
            var s = new LivingWorldSettings { simulateEconomy = false };
            Raw.SetValue(s, level);
            string file = Path.Combine(dir.Path, $"level{level}.xml");
            Save(file, s);
            string text = File.ReadAllText(file);
            Require(text.Contains($"<mapDetail>{level}</mapDetail>"), $"level {level}: the file written back has no <mapDetail>{level}</mapDetail>");
            Load(file, out LivingWorldSettings loaded);
            Require(loaded != null && !loaded.simulateEconomy, $"level {level}: the file did not load");
            Require(DetailOf(loaded) == level && RawOf(loaded) == level, $"level {level}: reloaded as {DetailOf(loaded)}/{RawOf(loaded)}, expected {level}");
        }
    }

    /// <summary>The reset puts the detail back to the default and touches no other setting (G1: appearance only, never the simulation).</summary>
    private static void ResetOnly()
    {
        RequireMembers();
        var s = new LivingWorldSettings { simulateEconomy = false, borders = false };
        Raw.SetValue(s, 1); // Quiet
        Dictionary<string, object> before = Fields(s);
        Reset.Invoke(s, null);
        Require(DetailOf(s) == 0, $"after the reset the detail is {DetailOf(s)}, expected 0 (Current)");
        Dictionary<string, object> after = Fields(s);
        List<string> changed = before.Where(kv => !Equals(kv.Value, after[kv.Key])).Select(kv => kv.Key).ToList();
        Require(changed.SequenceEqual(new[] { "mapDetailRaw" }), $"the reset touched: {string.Join(", ", changed)}");
    }

    private static Dictionary<string, object> Fields(LivingWorldSettings s) =>
        typeof(LivingWorldSettings).GetFields(BindingFlags.Public | BindingFlags.Instance).ToDictionary(f => f.Name, f => f.GetValue(s));

    private static string Write(TempDir dir, string body)
    {
        string file = Path.Combine(dir.Path, "in.xml");
        File.WriteAllText(file, "<?xml version=\"1.0\" encoding=\"utf-8\"?>\n<SettingsBlock><ModSettings Class=\"LivingWorld.LivingWorldSettings\">" + body + "</ModSettings></SettingsBlock>");
        return file;
    }

    private static void Load(string file, out LivingWorldSettings loaded)
    {
        loaded = null;
        Require(Scribe.mode == LoadSaveMode.Inactive, "a Scribe session is open");
        Scribe.loader.InitLoading(file);
        try
        {
            Scribe_Deep.Look(ref loaded, "ModSettings");
        }
        finally
        {
            Scribe.loader.FinalizeLoading();
        }
    }

    private static void Save(string file, LivingWorldSettings s)
    {
        Require(Scribe.mode == LoadSaveMode.Inactive, "a Scribe session is open");
        Scribe.saver.InitSaving(file, "SettingsBlock");
        try
        {
            Scribe_Deep.Look(ref s, "ModSettings");
        }
        finally
        {
            Scribe.saver.FinalizeSaving();
        }
    }

    private sealed class TempDir : IDisposable
    {
        internal readonly string Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "lw-mapdetail-" + Guid.NewGuid().ToString("N"));
        internal TempDir() => Directory.CreateDirectory(Path);
        public void Dispose()
        {
            try { Directory.Delete(Path, recursive: true); }
            catch (IOException) { }
        }
    }
}
