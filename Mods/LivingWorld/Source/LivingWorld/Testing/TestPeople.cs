using RimWorld;
using Verse;

namespace LivingWorld.Testing
{
    /// <summary>People for tests. PawnGenerator.GeneratePawn(kind, faction) can hand out a living world pawn again, even a faction's leader, and add relatives:
    /// a test that cleans up after itself then destroys real people. tools/lint-mod.py (rule new-person) keeps the short form out of the tests.</summary>
    internal static class TestPeople
    {
        internal static Pawn New(PawnKindDef kind, Faction faction, float? age = null) =>
            PawnGenerator.GeneratePawn(new PawnGenerationRequest(kind, faction, forceGenerateNewPawn: true, canGeneratePawnRelations: false,
                fixedBiologicalAge: age, fixedChronologicalAge: age));
    }
}
