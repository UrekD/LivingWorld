using System;
using System.IO;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using LudeonTK;
using Verse;

namespace LivingWorld.Testing;

// Private test profiles only. Closing the real dialog writes settings even on failure.
internal sealed class HistorySettingsScope : IDisposable
{
    internal readonly LivingWorldMod Mod = LoadedModManager.GetMod<LivingWorldMod>();
    private readonly bool dev = Prefs.DevMode, verbose = Prefs.LogVerbose, reset = Prefs.ResetModsConfigOnCrash, god = DebugSettings.godMode;
    private readonly Dialog_DevPalette palette = Find.WindowStack.WindowOfType<Dialog_DevPalette>();
    private readonly (FieldInfo field, object value)[] settings = typeof(LivingWorldSettings)
        .GetFields(BindingFlags.Instance | BindingFlags.Public).Select(f => (f, f.GetValue(LivingWorldMod.Stored))).ToArray();
    private readonly (FieldInfo field, object value)[] buffers;
    private readonly (string path, byte[] bytes)[] files;

    internal HistorySettingsScope()
    {
        buffers = new[] { "historyBuffer", "historyDevMode", "historyLastValue", "capBuffer", "settingsScroll", "settingsHeight" }
            .Select(name => AccessTools.Field(typeof(LivingWorldMod), name)).Select(f => (f, f.GetValue(Mod))).ToArray();
        string config = (string)AccessTools.Method(typeof(LoadedModManager), "GetSettingsFilename")
            .Invoke(null, new object[] { Mod.Content.FolderName, Mod.GetType().Name });
        files = new[] { config, GenFilePaths.PrefsFilePath }.Select(p => (p, File.Exists(p) ? File.ReadAllBytes(p) : null)).ToArray();
    }

    internal int ReadYears() => LoadedModManager.ReadModSettings<LivingWorldSettings>(Mod.Content.FolderName, Mod.GetType().Name).historyYears;
    internal bool UnrelatedUnchanged() => settings.All(x => x.field.Name == "historyYears" || Equals(x.field.GetValue(LivingWorldMod.Stored), x.value));

    public void Dispose()
    {
        foreach (var (f, value) in settings) f.SetValue(LivingWorldMod.Stored, value);
        foreach (var (f, value) in buffers) f.SetValue(Mod, value);
        Prefs.DevMode = dev;
        Prefs.LogVerbose = verbose;
        Prefs.ResetModsConfigOnCrash = reset;
        DebugSettings.godMode = god;
        if (palette != null && !Find.WindowStack.IsOpen(palette)) Find.WindowStack.Add(palette);
        foreach (var (p, bytes) in files)
            if (bytes == null) File.Delete(p);
            else File.WriteAllBytes(p, bytes);
    }
}
