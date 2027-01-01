using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using Verse;
using Verse.AI;
using Verse.AI.Group;

namespace LivingWorld.Testing;

public static partial class CompatChecks
{
    // A final toil with Trading Control's two relevant effects. Run it against
    // real visit and trade lords and let the game's map exits settle each visit.
    private sealed class DismissJob : JobDriver
    {
        private Pawn DismissTarget => job.targetA.Pawn;
        public override bool TryMakePreToilReservations(bool errorOnFailed) => true;
        protected override IEnumerable<Toil> MakeNewToils()
        {
            yield return new Toil { initAction = () =>
            {
                Pawn selected = DismissTarget;
                selected.mindState.traderDismissed = true;
                selected.Map.lordManager.RemoveLord(selected.GetLord());
            }};
        }

        internal void Run(Pawn selected)
        {
            job = new Job { targetA = selected };
            MakeNewToils().Single().initAction();
        }
    }

    private static string DismissGroup()
    {
        var harmony = new Harmony("urekd.livingworld.test.dismiss");
        try
        {
            WChk("dismiss", !TradingControlCompat.Patch(harmony, typeof(JobDriver))
                && TradingControlCompat.Patch(harmony, typeof(DismissJob)), "dismissal job binding");
            RoundsChecks.Dismissed(ContextKind.Trade, new DismissJob().Run);
            RoundsChecks.Dismissed(ContextKind.Visit, new DismissJob().Run);
        }
        finally { harmony.UnpatchAll(harmony.Id); }
        return null;
    }
}
