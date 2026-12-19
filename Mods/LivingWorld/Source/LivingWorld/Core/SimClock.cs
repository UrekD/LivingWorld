using System;
using Verse;

namespace LivingWorld
{
    /// <summary>
    /// Simulation time. Equals game time, except while history is generated before the landing: then it runs in the
    /// past (Offset &lt; 0), so wars, foundings and chronicle entries get their real (earlier) dates.
    /// <see cref="InHistory"/> is an explicit flag, set only by a <see cref="HistoryScope"/> (or a test restoring a saved <see cref="State"/>),
    /// so it no longer follows the sign of the offset.
    /// </summary>
    public static class SimClock
    {
        public static int Offset { get; private set; }
        public static bool InHistory { get; private set; }

        // The tick base a history run counts from. The engine will not hold the clock still for the chunked generator:
        // CurTimeSpeed = Paused is refused at world start (TickManager.PlayerCanControl is false while the start screen
        // fades), so the real loop keeps ticking between the pump's frames and Find.TickManager.TicksGame creeps (measured:
        // 1 -> 57 over one run). Every date history writes - ruler temperament (Rulers.TraitSeed), goals, ages, war dates -
        // reads SimClock.Now, so those creeping ticks reseed the factions and desync the chunked run from the synchronous one
        // (and from itself run to run). Freezing the base at the tick history starts on makes those dates identical to the
        // synchronous driver's (which runs in a single tick) and identical across runs. Anchored on every live -> history
        // transition, so a harness that fakes history with Restore(state) keeps today's behaviour (the base is the live tick).
        internal static int FrozenTicks { get; private set; }
        internal static int FrozenTicksAbs { get; private set; }

        public static int Now => (InHistory ? FrozenTicks : Find.TickManager.TicksGame) + Offset;
        public static int TicksAbs => (InHistory ? FrozenTicksAbs : GenTicks.TicksAbs) + Offset;

        /// <summary>The clock's whole state, for a harness that sets it in one method and puts it back in another.</summary>
        public readonly record struct State(bool InHistory, int Offset);

        public static State Save() => new State(InHistory, Offset);

        public static void Restore(State state)
        {
            if (state.InHistory && !InHistory)
            {
                FrozenTicks = Find.TickManager.TicksGame;
                FrozenTicksAbs = GenTicks.TicksAbs;
            }
            InHistory = state.InHistory;
            Offset = state.Offset;
        }

        /// <summary>Runs the clock in the past until the scope is disposed (then the previous state is back).</summary>
        public static HistoryScope History(int offset) => new HistoryScope(offset);

        /// <summary>Back to the live clock (a new component, a loaded game: nothing of an earlier scope may leak).</summary>
        public static void Reset() => Restore(default);
    }

    /// <summary>A stretch of history: <see cref="SimClock.InHistory"/> is true and the offset is the scope's until disposal.</summary>
    public sealed class HistoryScope : IDisposable
    {
        private readonly SimClock.State previous;

        public HistoryScope(int offset)
        {
            previous = SimClock.Save();
            SimClock.Restore(new SimClock.State(true, offset));
        }

        /// <summary>Moves the clock inside the scope (the flag stays on).</summary>
        public void SetOffset(int offset) => SimClock.Restore(new SimClock.State(true, offset));

        public void Dispose() => SimClock.Restore(previous);
    }
}
