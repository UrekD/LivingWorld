using System.Collections.Generic;
using HarmonyLib;
using Verse;

namespace LivingWorld.Testing
{
    /// <summary>The game draws a message on one line and never wraps it. A text that leaves a 1280 wide screen fails the test run it appears in.</summary>
    [HarmonyPatch(typeof(Messages), nameof(Messages.Message), typeof(Message), typeof(bool))]
    internal static class MessageWidth
    {
        /// <summary>About 7 units a letter on 1280.</summary>
        private const int MaxLetters = 180; // MessageLines splits at 170
        private static readonly HashSet<string> tooLong = new HashSet<string>();

        private static void Postfix(Message msg)
        {
            if (!AutoTest.Active || msg?.text == null) return;
            NestedTags.Look("message", msg.text);
            string text = msg.text.StripTags();
            if (text.Length > MaxLetters || text.Contains("\n")) tooLong.Add(text);
        }

        internal static IEnumerable<string> Problems()
        {
            // The splitter itself: whole sentences in their order, a number like 2.4 stays together, a short text is one line as it was.
            string first = "A war band of <color=#FF0000>" + new string('x', 90) + "</color> marches on a town of your friends.", second = "It arrives in about 2.4 days, and then it camps before the walls for a day or more.";
            List<string> lines = MessageLines.Split(first + " " + second);
            if (lines.Count != 2 || lines[0] != first || lines[1] != second || MessageLines.Split(second).Count != 1)
                yield return $"MessageLines.Split no longer splits at the ends of sentences: {lines.Count} lines: {string.Join(" | ", lines)}";
            foreach (string text in tooLong)
                yield return $"a message of {text.Length} letters runs off the screen, messages never wrap. Send it with MessageLines.Send, which splits at the ends of sentences; if it did, one sentence alone is too long: make two of it (Languages/English/Keyed): '{text}'";
        }
    }
}
