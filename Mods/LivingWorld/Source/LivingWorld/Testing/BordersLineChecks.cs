using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using UnityEngine;
using Verse;

namespace LivingWorld.Testing;

/// <summary>Plan "normal": the line of a faction's neighbours is drawn on every frame for every card, so it is measured once and kept until the names, the room or the language change.</summary>
[HarmonyPatch(typeof(WorldChecks), nameof(WorldChecks.Register))]
internal static class BordersLineChecks
{
    private static void Postfix()
    {
        if (AutoTest.Plan == "normal") AutoTest.Checks.Insert(0, Run);
    }

    private static IEnumerable<string> Run()
    {
        var bad = new List<string>();
        void Expect(bool ok, string message) { if (!ok) bad.Add("borders line: " + message); }
        GameFont font = Text.Font;
        Text.Font = GameFont.Small;
        try
        {
            var names = Enumerable.Range(1, 6).Select(i => "The Free Union of Western Hill " + i).ToList();
            float room = Text.CalcSize("LW_Faction_Borders".Translate(string.Join(", ", names.Take(3))).Resolve()).x;
            (string line, int measured) Ask(List<string> of, float width)
            {
                int before = ChroniclePage.bordersMeasured;
                string line = ChroniclePage.BordersLine(of, width);
                return (line, ChroniclePage.bordersMeasured - before);
            }
            var first = Ask(names, room);
            Expect(first.measured > 1 && first.line.Contains(names[0]) && !first.line.Contains(names[5]) && Text.CalcSize(first.line).x <= room, $"six neighbours in {room:F0} give '{first.line}' after {first.measured} measures");
            var again = Ask(new List<string>(names), room);
            Expect(again.line == first.line && again.measured == 0, $"the same neighbours were measured {again.measured} times more: '{again.line}'");
            var wide = Ask(names, room * 4f);
            Expect(wide.measured > 0 && names.All(wide.line.Contains), $"with four times the room the line is '{wide.line}'");
            names[0] = "New Blackwater Haven";
            var renamed = Ask(names, room);
            Expect(renamed.measured > 0 && renamed.line.Contains(names[0]), $"after a change of name the line is '{renamed.line}'");
            Log.Message($"[LivingWorld:test] borders line: {first.measured} measures, then {again.measured}: {first.line}");
        }
        finally { Text.Font = font; }
        return bad;
    }
}
