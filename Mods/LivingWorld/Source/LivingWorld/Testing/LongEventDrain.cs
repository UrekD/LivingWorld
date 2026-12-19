using Verse;

namespace LivingWorld.Testing
{
    /// <summary>
    /// Bounded pump of the queued long events (v0.4 s13 diagnosis and round2, .work/evidence-v04-s13). The whole check
    /// suite runs inside one frame, and HugsLib queues a Map.FinalizeInit "OnMapLoaded" event for every map generated
    /// synchronously here; until the pump runs, every later check in the burst sees the world as busy (the relief gizmo
    /// and the other gated commands stay hidden) and the fixture cases that depend on them fail. A real game drains
    /// between frames; the fixture has no frames. Call it after every synchronous map generation and around the
    /// save/reload boundary, wherever the suite creates maps or saves within one frame.
    /// </summary>
    internal static class LongEventDrain
    {
        public static void Drain(string tag)
        {
            int guard = 64;
            while (LongEventHandler.AnyEventNowOrWaiting && guard-- > 0)
                LongEventHandler.LongEventsUpdate(out _);
            if (LongEventHandler.AnyEventNowOrWaiting)
                Log.Warning($"[LivingWorld:test] {tag}: a long event survived the drain; the burst may read the world as busy");
        }
    }
}