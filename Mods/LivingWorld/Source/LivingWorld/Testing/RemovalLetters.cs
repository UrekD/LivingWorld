using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace LivingWorld.Testing;

// Also compiled into the standalone probe. Only the game's types may appear here.
internal static class RemovalLetters
{
    internal static string Create(Settlement a, Settlement b, StandardLetter war)
    {
        StandardLetter visitor = (StandardLetter)LetterMaker.MakeLetter("Visitors", "Visitors have arrived.", LetterDefOf.PositiveEvent,
            new LookTargets(b), b.Faction);
        Find.LetterStack.ReceiveLetter(visitor);
        return $"reeve=1\ntick={Find.TickManager.TicksGame}\n" + Row("war", war, a) + Row("visitor", visitor, b);

        static string Row(string key, Letter letter, Settlement town) =>
            $"{key}={letter.ID}\n{key}Target={town.ID}\n{key}Faction={town.Faction.loadID}\n";
    }

    internal static void Check(Dictionary<string, int> values, List<string> bad)
    {
        if (!Find.TickManager.Paused || Find.TickManager.TicksGame != values["tick"]) bad.Add("time passed before the removal inspection");
        CheckOne("war", "War declared", "Two neighbours have gone to war.");
        CheckOne("visitor", "Visitors", "Visitors have arrived.");

        void CheckOne(string key, string label, string body)
        {
            var letter = Find.LetterStack.LettersListForReading.OfType<StandardLetter>().SingleOrDefault(l => l.ID == values[key]);
            if (letter == null || letter.Label.RawText != label || letter.Text.RawText != body
                || letter.relatedFaction?.loadID != values[key + "Faction"] || letter.lookTargets?.IsValid != true
                || letter.lookTargets.targets.Count != 1 || letter.lookTargets.PrimaryTarget.WorldObject?.ID != values[key + "Target"])
            {
                bad.Add($"lost or changed {key} letter {values[key]}");
                return;
            }
            var text = typeof(DiaOption).GetField("text", BindingFlags.Instance | BindingFlags.NonPublic);
            if (letter.Choices.Count(o => !o.disabled && o.action != null && (string)text.GetValue(o) == "Close".Translate().Resolve()) != 1)
                bad.Add($"{key} letter has no unique working Close");
        }
    }

    internal static Dictionary<string, int> Read(string name) =>
        File.ReadAllLines(Path.Combine(GenFilePaths.SavedGamesFolderPath, name + ".info"))
            .Select(line => line.Split('=')).ToDictionary(pair => pair[0], pair => int.Parse(pair[1]));
}
