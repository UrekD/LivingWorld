using System.Linq;
using System.Xml.Linq;
using Verse;

namespace LivingWorld.Testing;

/// <summary>Choose a side (Story/Sides.cs) on a save of an earlier release: the file has no side field, no war has a side after the load, and no letter offers one for a war already running.</summary>
internal static partial class UpgradeChecks
{
    private static void RegisterSides()
    {
        bool fieldAbsent;
        try { fieldAbsent = SavedComponent(AutoTest.LoadSaveName)?.Descendants("playerSide").Any() != true; }
        catch (System.Exception e) { Fail("side-field", "the old save's component could not be read: " + e.Message); return; }
        AutoTest.OnBegin.Add(() =>
        {
            var comp = LivingWorldComponent.Instance;
            Case("side-field", fieldAbsent, "the old save already has playerSide: this is not a save from before the feature");
            bool required = AutoTest.LoadSaveName == "war21";
            if (!required && comp.wars.Count == 0) Info("side-none", "no wars in this input");
            else Case("side-none", comp.wars.Count > 0 && comp.wars.All(w => w.playerSide == -1 && w.playerSideSince == -1 && w.playerSideUntil == -1 && w.sideLetterId == -1),
                "a war of the old save has a side or a letter: " + string.Join(", ", comp.wars.Where(w => w.playerSide != -1 || w.sideLetterId != -1).Select(w => $"{w.id}:{w.playerSide}/{w.sideLetterId}")));
            Case("side-nothing-stands", Sides.Current(comp) == null && Sides.Enemy(comp) == null, "the colony stands somewhere after the load");
            int offering = Find.LetterStack.LettersListForReading.OfType<StandardLetter>().Count(l => Sides.Options(l) != null);
            int letters = Find.LetterStack.LettersListForReading.OfType<StandardLetter>().Count();
            if (!required && letters == 0) Info("side-no-letter", "no standard letters in this input");
            else Case("side-no-letter", letters > 0 && offering == 0, $"{offering} letters of the old save offer a side for a war already running");
        });
    }
}
