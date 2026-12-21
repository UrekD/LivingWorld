using HarmonyLib;
using RimWorld;
using Verse.AI;

namespace LivingWorld
{
    /// <summary>
    /// 1.7 Odyssey: StartJob calls Notify_JobStarted after the first toil, so a job that ended at once is already back in
    /// the pool (def cleared) and a flying pawn throws "Exception ticking Chicken"; the job is over, so there is nothing to notify.
    /// </summary>
    [HarmonyPatch(typeof(Pawn_FlightTracker), nameof(Pawn_FlightTracker.Notify_JobStarted))]
    public static class Patch_FlightTracker_Notify_JobStarted
    {
        public static bool Prefix(Job job) => job?.def != null;
    }
}
