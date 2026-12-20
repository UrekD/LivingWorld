using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using Verse;

namespace LivingWorld
{
    /// <summary>
    /// v0.5 robustness fix: Living World installed and active twice. A local/kit copy next to the Steam Workshop
    /// copy (which the engine renames to <c>&lt;packageId&gt;_steam</c>, ModLister.TryAddMod) loads LivingWorld.dll
    /// twice; on runtimes that keep both assemblies, type identity and the def database split: faction trait defs
    /// fail to load and the world simulation silently stops. The cause is in the engine, so the fix is to fail
    /// loudly: one error log naming both
    /// folders and what to do, plus a one-time main-menu warning. A single copy changes nothing.
    /// </summary>
    public static class DuplicateInstall
    {
        public const string PackageId = "urekd.livingworld";
        internal const string SteamPostfix = "_steam"; // ModMetaData.SteamModPostfix

        /// <summary>Set by <see cref="Check"/> when more than one copy is active; the main-menu hook shows the warning once.</summary>
        internal static bool Detected { get; private set; }
        internal static string FoldersText { get; private set; }
        private static bool Shown;

        /// <summary>Is this package id ours, with or without the engine's _steam postfix (case-insensitive; the engine lowercases ids itself)?</summary>
        internal static bool IsOurs(string packageId)
        {
            if (string.IsNullOrEmpty(packageId)) return false;
            string id = packageId.EndsWith(SteamPostfix, StringComparison.OrdinalIgnoreCase)
                ? packageId.Substring(0, packageId.Length - SteamPostfix.Length)
                : packageId;
            return id.Equals(PackageId, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>The pure counter the check feeds fake entries to: how many of these package ids are Living World's.</summary>
        internal static int CountCopies(IEnumerable<string> packageIds)
        {
            int count = 0;
            foreach (string id in packageIds) if (IsOurs(id)) count++;
            return count;
        }

        /// <summary>The warning's text: names every folder and says what to do (translated key, LW_DuplicateInstall_Error).</summary>
        internal static string WarningText(IEnumerable<string> folders) =>
            "LW_DuplicateInstall_Error".Translate(string.Join("; ", folders).Named("FOLDERS"));

        /// <summary>The package ids of the running mods (the engine's list; the _steam-renamed Workshop copy included).</summary>
        internal static IEnumerable<string> RunningPackageIds()
        {
            foreach (ModContentPack pack in LoadedModManager.RunningMods) yield return pack?.PackageId;
        }

        /// <summary>The folders of every active Living World copy, in running order.</summary>
        internal static List<string> ActiveFolders()
        {
            var folders = new List<string>();
            foreach (ModContentPack pack in LoadedModManager.RunningMods)
                if (pack != null && IsOurs(pack.PackageId)) folders.Add(pack.RootDir);
            return folders;
        }

        /// <summary>The startup check: one loud error (once, from the first copy) when more than one copy is active.</summary>
        public static void Check()
        {
            List<string> folders = ActiveFolders();
            if (folders.Count <= 1) return;
            Detected = true;
            FoldersText = string.Join("; ", folders);
            if (IsFirstCopy(folders)) LWLog.Error(WarningText(folders));
        }

        /// <summary>Both assembly copies run Check() at startup; only the copy whose pack comes first logs, so the error appears once.</summary>
        private static bool IsFirstCopy(List<string> folders)
        {
            Mod self = LoadedModManager.GetMod<LivingWorldMod>();
            string mine = self?.Content?.RootDir;
            return mine == null || mine == folders[0];
        }

        /// <summary>The one-time main-menu warning (the main menu is the only place every session passes through).</summary>
        internal static void MaybeShowWarning()
        {
            if (!Detected || Shown || Find.WindowStack == null) return;
            Shown = true;
            // Both assembly copies run this in the same frame: whichever finds the other's dialog on the stack stays quiet.
            if (Find.WindowStack.Windows.Any(w => w.GetType().Name == nameof(Dialog_DuplicateInstall))) return;
            Find.WindowStack.Add(new Dialog_DuplicateInstall("LW_DuplicateInstall_Dialog".Translate(FoldersText.Named("FOLDERS"))));
        }

        /// <summary>Shows the warning once while the main menu draws.</summary>
        [HarmonyPatch(typeof(MainMenuDrawer), "MainMenuOnGUI")]
        private static class Patch_MainMenuDrawer_Warning
        {
            private static void Prefix() => DuplicateInstall.MaybeShowWarning();
        }
    }

    /// <summary>The warning dialog; its class name is the cross-assembly "already shown" marker (two assemblies, two Type objects, one name).</summary>
    public class Dialog_DuplicateInstall : Dialog_MessageBox
    {
        public Dialog_DuplicateInstall(TaggedString text) : base(text) { }
    }
}
