using Verse;

namespace LivingWorld
{
    /// <summary>Cumulative colony arms memory for one pair of peoples who are enemies by birth and have no declared war.</summary>
    public sealed class ArmsPairLedger : IExposable
    {
        public int schemaVersion = 1;
        public int factionA = -1, factionB = -1;
        public float armsA, armsB;
        public int armsNotedA, armsNotedB;
        public bool armsBoth;
        /// <summary>A persistent cause id for this pair's silent chronicle entries; it is not a declaration.</summary>
        public int chronicleId = -1;
        public int firstTick, lastTick;

        public void ExposeData()
        {
            Scribe_Values.Look(ref schemaVersion, "schema", 1);
            Scribe_Values.Look(ref factionA, "a", -1);
            Scribe_Values.Look(ref factionB, "b", -1);
            Scribe_Values.Look(ref armsA, "armsA");
            Scribe_Values.Look(ref armsB, "armsB");
            Scribe_Values.Look(ref armsNotedA, "armsNotedA");
            Scribe_Values.Look(ref armsNotedB, "armsNotedB");
            Scribe_Values.Look(ref armsBoth, "armsBoth");
            Scribe_Values.Look(ref chronicleId, "chronicleId", -1);
            Scribe_Values.Look(ref firstTick, "firstTick");
            Scribe_Values.Look(ref lastTick, "lastTick");
        }
    }
}
