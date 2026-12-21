using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using Verse;

namespace LivingWorld
{
    /// <summary>
    /// Living World active twice (a local copy beside the Steam Workshop copy, which the engine renames to
    /// <c>&lt;packageId&gt;_steam</c>) splits type identity and the def database, so the simulation silently stops; fail loudly instead.
    /// </summary>
    public static class DuplicateInstall
    {
        public const string PackageId = "urekd.livingworld";
        internal const string SteamPostfix = "_steam"; // ModMetaData.SteamModPostfix

        /// <summary>Set when more than one copy is active; the main-menu hook shows the warning once.</summary>
        internal static bool Detected { get; private set; }
        internal static string FoldersText { get; private set; }
        private static bool Shown;

        /// <summary>Whether packageId is ours, with or without the engine's _steam postfix (the engine lowercases ids itself).</summary>
        internal static bool IsOurs(string packageId)
        {
            if (string.IsNullOrEmpty(packageId)) return false;
            string id = packageId.EndsWith(SteamPostfix, StringComparison.OrdinalIgnoreCase)
                ? packageId.Substring(0, packageId.Length - SteamPostfix.Length)
                : packageId;
            return id.Equals(PackageId, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>How many of these package ids are Living World's; pure, so checks can feed fake entries.</summary>
        internal static int CountCopies(IEnumerable<string> packageIds)
        {
            int count = 0;
            foreach (string id in packageIds) if (IsOurs(id)) count++;
            return count;
        }

        /// <summary>The warning's text naming every folder (LW_DuplicateInstall_Error); paths are inserted after the template
        /// is resolved so their case survives.</summary>
        internal static string WarningText(IEnumerable<string> folders) =>
            ResolvedWithFolders("LW_DuplicateInstall_Error", string.Join("; ", folders));

        /// <summary>The dialog's text, with the folder paths inserted the same way (N8).</summary>
        internal static string DialogText(string folders) => ResolvedWithFolders("LW_DuplicateInstall_Dialog", folders);

        /// <summary>The template resolved first, then the folders inserted: resolving with the paths inside capitalises them
        /// ("/mods/..." becomes "/Mods/..."), which breaks them on case-sensitive file systems.</summary>
        private static string ResolvedWithFolders(string key, string folders) =>
            key.Translate().Resolve().Replace("{FOLDERS}", folders);

        /// <summary>The package ids of all running mods, the _steam-renamed Workshop copy included.</summary>
        internal static IEnumerable<string> RunningPackageIds()
        {
            foreach (ModContentPack pack in LoadedModManager.RunningMods) yield return pack?.PackageId;
        }

        /// <summary>The folders of every active copy, in running order.</summary>
        internal static List<string> ActiveFolders()
        {
            var folders = new List<string>();
            foreach (ModContentPack pack in LoadedModManager.RunningMods)
                if (pack != null && IsOurs(pack.PackageId)) folders.Add(pack.RootDir);
            return folders;
        }

        /// <summary>One loud error, logged once from the first copy, when more than one copy is active.</summary>
        public static void Check()
        {
            List<string> folders = ActiveFolders();
            if (folders.Count <= 1) return;
            Detected = true;
            FoldersText = string.Join("; ", folders);
            if (IsFirstCopy(folders)) LWLog.Error(WarningText(folders));
        }

        /// <summary>Both assembly copies run Check(); only the first-listed pack logs, so the error appears once.</summary>
        private static bool IsFirstCopy(List<string> folders)
        {
            Mod self = LoadedModManager.GetMod<LivingWorldMod>();
            string mine = self?.Content?.RootDir;
            return mine == null || mine == folders[0];
        }

        /// <summary>Shown once; the main menu is the only place every session passes through.</summary>
        internal static void MaybeShowWarning()
        {
            if (!Detected || Shown || Find.WindowStack == null) return;
            Shown = true;
            // Both assembly copies run this in the same frame: whichever finds the other's dialog on the stack stays quiet.
            if (Find.WindowStack.Windows.Any(w => w.GetType().Name == nameof(Dialog_DuplicateInstall))) return;
            Find.WindowStack.Add(new Dialog_DuplicateInstall(DialogText(FoldersText)));
        }

        [HarmonyPatch(typeof(MainMenuDrawer), "MainMenuOnGUI")]
        private static class Patch_MainMenuDrawer_Warning
        {
            private static void Prefix() => DuplicateInstall.MaybeShowWarning();
        }
    }

    /// <summary>The warning dialog; its class name is the cross-assembly "already shown" marker (two assemblies, one name).</summary>
    public class Dialog_DuplicateInstall : Dialog_MessageBox
    {
        public Dialog_DuplicateInstall(TaggedString text) : base(text) { }
    }
}
