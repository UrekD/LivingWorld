using System.Reflection;
using HarmonyLib;
using Verse;

namespace LivingWorld.Testing
{
    /// <summary>
    /// While the raid retry tests run, vanilla's pawn generation returns new pawns with no relations: a raid's request allows redressing
    /// a free world pawn (which the test's clean-up would then destroy) and generating relatives (which can change a colonist's family and
    /// add world pawns). Patched on <see cref="Enable"/> and removed on <see cref="Disable"/>, never by <c>PatchAll</c> (not a
    /// <c>[HarmonyPatch]</c> class, which would be patched in every game); the prefix does nothing outside that window.
    /// </summary>
    public static class Patch_PawnGenerator_FreshUnrelated
    {
        private const string Id = "urekd.livingworld.test.freshpawns";

        private static Harmony harmony;
        private static MethodBase original;

        public static bool On { get; private set; }

        /// <summary>Requests the prefix made fresh and unrelated since <see cref="Enable"/>; 0 after a raid came means it never applied.</summary>
        public static int Seen { get; private set; }

        public static void Enable()
        {
            Seen = 0;
            harmony ??= new Harmony(Id);
            original ??= AccessTools.Method(typeof(PawnGenerator), nameof(PawnGenerator.GeneratePawn), new[] { typeof(PawnGenerationRequest) });
            harmony.Patch(original, prefix: new HarmonyMethod(typeof(Patch_PawnGenerator_FreshUnrelated), nameof(Prefix)));
            On = true;
        }

        public static void Disable()
        {
            On = false;
            if (original != null) harmony?.Unpatch(original, HarmonyPatchType.Prefix, Id);
        }

        public static void Prefix(ref PawnGenerationRequest request)
        {
            if (!On) return;
            request.ForceGenerateNewPawn = true;
            request.CanGeneratePawnRelations = false;
            Seen++;
        }
    }
}
