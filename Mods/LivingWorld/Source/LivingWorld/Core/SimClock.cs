using System;
using RimWorld;
using Verse;

namespace LivingWorld
{
    /// <summary>
    /// Simulation time: game time, except while history is generated before the landing, when it runs in the past
    /// (Offset &lt; 0) so wars, foundings and chronicle entries get their real dates. InHistory is an explicit flag set only by a <see cref="HistoryScope"/> (or a test), not by the offset's sign.
    /// </summary>
    public static class SimClock
    {
        public static int Offset { get; private set; }
        public static bool InHistory { get; private set; }

        // The engine will not hold the clock still during history generation (Paused is refused at world start and
        // TicksGame creeps), which would reseed every date history writes; freezing the base keeps them identical across runs.
        internal static int FrozenTicks { get; private set; }
        internal static int FrozenTicksAbs { get; private set; }

        public static int Now => (InHistory ? FrozenTicks : Find.TickManager.TicksGame) + Offset;
        public static int TicksAbs => (InHistory ? FrozenTicksAbs : LiveTicksAbs) + Offset;

        /// <summary>The clock of a world whose history runs before the landing: day 0 of the year, hour 6 (null: the game's own).
        /// The game's clock follows the tile picked on the site page there, first a random one; the past must not.</summary>
        internal const int LandingBaseTicksAbs = 6 * GenDate.TicksPerHour;

        internal static int? LandingBase { get; private set; }

        private static int LiveTicksAbs => LandingBase ?? GenTicks.TicksAbs;

        /// <summary>Holds the absolute clock at <see cref="LandingBaseTicksAbs"/> until the landing (<see cref="LeaveLandingBase"/>).</summary>
        internal static void HoldLandingBase() => LandingBase = LandingBaseTicksAbs;

        /// <summary>The landing's clock is known: the game's own again; a history that still runs goes on from the moved base.</summary>
        internal static void LeaveLandingBase(int shift)
        {
            LandingBase = null;
            if (InHistory) FrozenTicksAbs += shift;
        }

        /// <summary>The clock's whole state, for a harness that sets it in one method and puts it back in another.</summary>
        public readonly record struct State(bool InHistory, int Offset);

        public static State Save() => new State(InHistory, Offset);

        public static void Restore(State state)
        {
            if (state.InHistory && !InHistory)
            {
                FrozenTicks = Find.TickManager.TicksGame;
                FrozenTicksAbs = LiveTicksAbs;
            }
            InHistory = state.InHistory;
            Offset = state.Offset;
        }

        /// <summary>Runs the clock in the past until the scope is disposed (then the previous state is back).</summary>
        public static HistoryScope History(int offset) => new HistoryScope(offset);

        /// <summary>Back to the live clock (a new component, a loaded game: nothing of an earlier scope may leak).</summary>
        public static void Reset()
        {
            Restore(default);
            LandingBase = null;
        }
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
