using System.Collections.Generic;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace LivingWorld
{
    /// <summary>The mod's messages. The game draws a message on one line and never wraps it, so a long text is split at the ends of its sentences and shown as
    /// several, the first on top. tools/lint-mod.py (rule message) keeps the direct call out of the mod.</summary>
    internal static class MessageLines
    {
        /// <summary>About what a 1280 wide screen holds.</summary>
        internal const int MaxLetters = 170;

        internal static void Send(string text, MessageTypeDef def, bool historical = true) => Send(text, LookTargets.Invalid, def, historical);

        internal static void Send(string text, LookTargets targets, MessageTypeDef def, bool historical = true)
        {
            List<string> lines = Split(text);
            // The newest message stands on top: the rest goes first, without a sound of its own.
            for (int i = lines.Count - 1; i > 0; i--) Messages.Message(lines[i], targets, MessageTypeDefOf.SilentInput, historical);
            Messages.Message(lines[0], targets, def, historical);
        }

        /// <summary>The message itself carries the first line, so the caller can ask whether it is shown.</summary>
        internal static void Send(Message message, bool historical = true)
        {
            List<string> lines = Split(message.text);
            for (int i = lines.Count - 1; i > 0; i--) Messages.Message(lines[i], message.lookTargets, MessageTypeDefOf.SilentInput, historical);
            message.text = lines[0];
            Messages.Message(message, historical);
        }

        /// <summary>Whole sentences, as many as fit on a line. A single sentence that is too long stays whole: the tests report it (MessageWidth).</summary>
        internal static List<string> Split(string text)
        {
            var lines = new List<string>();
            if (text == null || !text.Contains("\n") && text.StripTags().Length <= MaxLetters)
            {
                lines.Add(text);
                return lines;
            }
            foreach (string paragraph in text.Split('\n'))
            {
                string line = "";
                foreach (string sentence in Sentences(paragraph.Trim()))
                {
                    if (line.Length > 0 && (line + " " + sentence).StripTags().Length > MaxLetters)
                    {
                        lines.Add(line);
                        line = "";
                    }
                    line = line.Length == 0 ? sentence : line + " " + sentence;
                }
                if (line.Length > 0) lines.Add(line);
            }
            if (lines.Count == 0) lines.Add(text);
            return lines;
        }

        private static IEnumerable<string> Sentences(string text)
        {
            int start = 0;
            for (int i = 0; i + 1 < text.Length; i++)
            {
                if (text[i] is not ('.' or '!' or '?') || text[i + 1] != ' ') continue;
                yield return text.Substring(start, i + 1 - start);
                start = i + 2;
            }
            if (start < text.Length) yield return text.Substring(start);
        }
    }
}
