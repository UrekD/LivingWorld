using RimWorld;
using Verse;

namespace LivingWorld
{
    internal enum WarCauseKind { Legacy, Ordinary, PlayerCall, Alliance, Reconquest, Unrecognised }

    /// <summary>
    /// A war between two NPC factions. The relation itself is vanilla goodwill; this record keeps what vanilla does not:
    /// when and why it started, battles, score, and how it ended (reconciled daily against the real relation).
    /// </summary>
    public class War : IExposable
    {
        public int id;
        public int factionA = -1, factionB = -1;
        public string nameA, nameB;
        public int startTicks;
        public int endTicks;
        public bool ended;
        /// <summary>Positive favours A.</summary>
        public float score;
        public int battles;
        public string cause;
        internal WarCauseKind causeKind;
        /// <summary>True for hostilities that predate the simulation (worldgen feuds).</summary>
        public bool ancient;
        public int chronicleId = -1;
        /// <summary>What the colony sold to side A / B in this war (counted silver, <see cref="ArmsTrade"/>), and the chronicle thresholds already noted for each.</summary>
        public float armsA, armsB;
        public int armsNotedA, armsNotedB;
        /// <summary>The colony has armed both sides (noted once).</summary>
        public bool armsBoth;

        public bool Active => !ended;

        internal string DurationText(int throughTick, bool shortForm = true)
        {
            long ticks = (long)throughTick - startTicks;
            return ticks > int.MaxValue
                ? "LW_Wars_LongDuration".Translate(ticks / GenDate.TicksPerYear).Resolve()
                : ((int)ticks).ToStringTicksToPeriod(allowSeconds: false, shortForm: shortForm);
        }

        public bool Involves(int factionId) => factionA == factionId || factionB == factionId;

        public int Other(int factionId) => factionA == factionId ? factionB : factionA;

        public bool Between(int a, int b) => (factionA == a && factionB == b) || (factionA == b && factionB == a);

        /// <summary>Score from one side's point of view.</summary>
        public float ScoreFor(int factionId) => factionA == factionId ? score : -score;

        public void AddScore(int winnerFactionId, float amount)
        {
            score += winnerFactionId == factionA ? amount : -amount;
            battles++;
        }

        public void ExposeData()
        {
            Scribe_Values.Look(ref id, "id");
            Scribe_Values.Look(ref factionA, "a", -1);
            Scribe_Values.Look(ref factionB, "b", -1);
            Scribe_Values.Look(ref nameA, "nameA");
            Scribe_Values.Look(ref nameB, "nameB");
            Scribe_Values.Look(ref startTicks, "start");
            Scribe_Values.Look(ref endTicks, "end");
            Scribe_Values.Look(ref ended, "ended");
            Scribe_Values.Look(ref score, "score");
            Scribe_Values.Look(ref battles, "battles");
            Scribe_Values.Look(ref cause, "cause");
            Scribe_Values.Look(ref causeKind, "causeKind", WarCauseKind.Legacy);
            Scribe_Values.Look(ref ancient, "ancient");
            Scribe_Values.Look(ref chronicleId, "chronicleId", -1);
            Scribe_Values.Look(ref armsA, "armsA");
            Scribe_Values.Look(ref armsB, "armsB");
            Scribe_Values.Look(ref armsNotedA, "armsNotedA");
            Scribe_Values.Look(ref armsNotedB, "armsNotedB");
            Scribe_Values.Look(ref armsBoth, "armsBoth");
        }
    }
}
