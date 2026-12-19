using System.Collections.Generic;
using System.Text;
using RimWorld;
using Verse;

namespace LivingWorld.Testing
{
    /// <summary>
    /// Equivalence of the two history paths: the synchronous WorldHistory.Generate (the pre-chunked behaviour) and the
    /// chunked GenerateChunked must produce the SAME history for the same seed - the check hashes every chronicle entry
    /// (id, tick, defName, text, causes, factions, actors, tile, place, figures) into one digest and logs
    /// [LivingWorld:chunk] phase=&lt;phase&gt; path=&lt;path&gt; digest=&lt;hex&gt;. Run the same seed/years through both
    /// phases (tools/history-chunk-equivalence.sh, LW_CHUNK_PHASE=sync vs the default chunked) and compare the digests;
    /// with LIVINGWORLD_DETERMINISM=1 the per-day [LivingWorld:det] lines must match line for line too.
    /// The phase comes from LW_CHUNK_PHASE (default: chunked) and is the ONLY difference between the two runs.
    /// </summary>
    internal static class HistoryChunkChecks
    {
        private static string digest;

        /// <summary>True when this run takes the synchronous path (LW_CHUNK_PHASE=sync); StartHistory honours it.</summary>
        internal static bool ForceSync => System.Environment.GetEnvironmentVariable("LW_CHUNK_PHASE") == "sync";

        internal static void Register() => AutoTest.Checks.Add(Check);

        private static IEnumerable<string> Check()
        {
            // A process that never generated a history (a loaded save with historyDone scribed, the unsafe-skip path,
            // which sets LastYearsUsed to 0) has nothing to digest: only a started-and-not-finished history is a problem.
            if (digest == null && WorldHistory.LastYearsUsed > 0) yield return "history never finished (no [LivingWorld:chunk] digest logged)";
            var comp = LivingWorldComponent.Instance;
            if (comp != null && !comp.historyDone) yield return "historyDone not set after generation";
            if (WorldHistory.Running) yield return "history still running at end of run";
        }

        /// <summary>Called from WorldHistory.Tail once the chronicle is final. Records and logs under autotest, and on plain
        /// runs too when LIVINGWORLD_CHUNK_DIGEST=1 (the equivalence script compares the digests; a normal run can opt in).</summary>
        internal static void OnHistoryDone(LivingWorldComponent comp)
        {
            if (!Testing.AutoTest.Active && System.Environment.GetEnvironmentVariable("LIVINGWORLD_CHUNK_DIGEST") != "1") return;
            string path = WorldHistory.LastWasChunked ? "chunked" : "sync";
            string phase = ForceSync ? "sync" : "chunked";
            ulong h = ChronicleDigest(comp);
            digest = h.ToString("x16");
            int entries = comp.chronicle?.Count ?? 0;
            LWLog.Message($"[LivingWorld:chunk] phase={phase} path={path} digest={digest} entries={entries}");
            if (DeterminismLog.Probe && comp?.chronicle != null)
            {
                foreach (ChronicleEntry e in comp.chronicle.entries)
                {
                    LWLog.Message($"[LivingWorld:chro] phase={phase} id={e.id} ta={e.ticksAbs} def={e.defName} cA={e.factionA} cB={e.factionB} wo={e.worldObjectId} tile={e.tile} pl={e.involvesPlayer} place={e.placeName} cause={e.causeId} txt={e.text}");
                }
            }
        }

        private static ulong ChronicleDigest(LivingWorldComponent comp)
        {
            var sb = new StringBuilder();
            var entries = comp.chronicle?.entries;
            if (entries != null)
            {
                foreach (ChronicleEntry e in entries)
                {
                    sb.Append(e.id).Append('|').Append(e.ticksAbs).Append('|').Append(e.defName)
                      .Append('|').Append(e.text).Append('|').Append(e.causeId).Append('|')
                      .Append(e.factionA).Append('|').Append(e.factionB).Append('|')
                      .Append(e.worldObjectId).Append('|').Append(e.tile).Append('|')
                      .Append(e.involvesPlayer).Append('|').Append(e.placeName).Append('|');
                    if (e.figures != null)
                    {
                        foreach (int f in e.figures) sb.Append(f).Append(',');
                    }
                    sb.Append('\n');
                }
            }
            return Fnv(sb.ToString());
        }

        private static ulong Fnv(string s)
        {
            ulong h = 14695981039346656037UL;
            foreach (byte b in Encoding.UTF8.GetBytes(s)) { h ^= b; h *= 1099511628211UL; }
            return h;
        }
    }
}
