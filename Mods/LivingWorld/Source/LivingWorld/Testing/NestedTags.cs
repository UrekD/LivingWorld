using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text.RegularExpressions;
using RimWorld;
using Verse;

namespace LivingWorld.Testing
{
    /// <summary>The game colours periods, silver and colonists each time a text is resolved. A resolved text put into another one that is resolved gets the tag twice:
    /// every message, letter and Chronicle entry of a test run is looked at, and one with a colour inside the same colour fails it.</summary>
    internal static class NestedTags
    {
        private static readonly Regex twice = new Regex("<color=([^>]+)>(?:(?!</color>).)*?<color=\\1>", RegexOptions.Singleline);
        private static readonly HashSet<string> found = new HashSet<string>();

        internal static bool In(string text) => text != null && twice.IsMatch(text);

        internal static void Look(string where, string text)
        {
            if (AutoTest.Active && In(text)) found.Add($"{where}: '{text}'");
        }

        /// <summary>A letter as it is saved: drawing it resolves it once more. The game's own have the fault too (the funeral a death allows), so only those our code or
        /// one of its incidents sends count.</summary>
        internal static void LookLetter(Letter letter)
        {
            string text = (letter as ChoiceLetter)?.Text.RawText;
            if (!In(text)) return;
            Type sender = new StackTrace().GetFrames().Select(f => f.GetMethod()?.DeclaringType)
                .FirstOrDefault(t => t != null && t != typeof(LetterStack) && t != typeof(NestedTags) && t != typeof(Patch_LetterStack_ReceiveLetter_Log));
            if (sender?.Assembly == typeof(NestedTags).Assembly || typeof(IncidentWorker).IsAssignableFrom(sender)) Look($"letter '{letter.Label.Resolve()}'", text);
        }

        internal static IEnumerable<string> Problems()
        {
            if (!In("in <color=#A><color=#A>3 days</color></color>") || In("<color=#A>3 days</color> and <color=#A>1 day</color>, <color=#B><color=#A>x</color></color>"))
                yield return "NestedTags.In no longer tells a colour inside the same colour from two side by side";
            foreach (string text in found)
                yield return "a text has a colour tag inside the same tag. Hand the inner text over unresolved, or without its tags (StripTags): " + text;
        }
    }
}
