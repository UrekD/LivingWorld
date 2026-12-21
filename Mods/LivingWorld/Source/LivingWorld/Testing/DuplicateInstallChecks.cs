using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using Verse;

namespace LivingWorld.Testing
{
    /// <summary>
    /// Two-copies detection: the counting helper fed two fake mod entries must
    /// find both copies and the warning must name them and say what to do; the live run (a single copy) must stay
    /// silent, and the main-menu hook must be applied (the warning's only way to reach the player).
    /// </summary>
    public static class DuplicateInstallChecks
    {
        public static void Register() => AutoTest.Checks.Add(Checks);

        private static IEnumerable<string> Checks()
        {
            const string local = "urekd.livingworld", workshop = "urekd.livingworld_steam";
            var bad = new List<string>();
            void Chk(bool ok, string what) { if (!ok) bad.Add($"two-copies: {what}"); }

            Chk(DuplicateInstall.CountCopies(new[] { local, workshop }) == 2, "two fake copies (local + _steam) were not counted as two");
            Chk(DuplicateInstall.CountCopies(new[] { local }) == 1, "one copy was not counted as one");
            Chk(DuplicateInstall.CountCopies(new[] { "ludeon.rimworld", local, "brrainz.harmony" }) == 1, "an unrelated mod next to one copy changed the count");
            Chk(DuplicateInstall.CountCopies(new[] { null, "UREKD.LIVINGWORLD_STEAM" }) == 1, "a null entry or different case broke the count");
            Chk(DuplicateInstall.CountCopies(new[] { "urekd.livingworldx", "urekd.livingworld.steam" }) == 0, "a look-alike package id was counted");

            string warning = DuplicateInstall.WarningText(new[] { "/fake/mods/LivingWorld", "/Fake/Steam/Workshop/123" });
            // The paths must keep their exact case: resolving text with them inside capitalises the first letter after ": ".
            Chk(warning.Contains("/fake/mods/LivingWorld", StringComparison.Ordinal)
                && warning.Contains("/Fake/Steam/Workshop/123", StringComparison.Ordinal), $"the warning does not name both folders with their exact case (text: '{warning}')");
            Chk(warning.Contains("installed twice"), "the warning does not say the mod is installed twice");
            // The mechanism guards of the run that showed a translated text without its argument: the raw value keeps
            // its placeholder, and the labelled argument resolves into it.
            string raw = "LW_DuplicateInstall_Error".Translate().ToString();
            Chk(raw.Contains("installed twice") && raw.Contains("{FOLDERS}"), $"the key does not resolve with its placeholder (text: '{raw}')");
            string probeNamed = "LW_DuplicateInstall_Error".Translate("PROBEVALUE".Named("FOLDERS")).ToString();
            Chk(probeNamed.Contains("PROBEVALUE"), $"the named argument does not resolve (text: '{probeNamed}')");

            int live = DuplicateInstall.CountCopies(DuplicateInstall.RunningPackageIds());
            Chk(live == DuplicateInstall.ActiveFolders().Count && live <= 1, $"the live run counts {live} copies, expected at most one");
            Chk(!DuplicateInstall.Detected, "the startup check detected a duplicate in a single-copy run");
            bool patched = Harmony.GetPatchInfo(AccessTools.Method(typeof(MainMenuDrawer), "MainMenuOnGUI"))
                ?.Prefixes.Any(p => p.owner == LivingWorldStartup.HarmonyId) == true;
            Chk(patched, "the main-menu warning hook is not applied");
            return bad;
        }
    }
}
