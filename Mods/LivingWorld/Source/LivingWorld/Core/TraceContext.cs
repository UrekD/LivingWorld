using Verse;

namespace LivingWorld
{
    internal static class TraceContext
    {
        internal static LivingWorldComponent Live
        {
            get
            {
                if (!UnityData.IsInMainThread || SimClock.InHistory || Current.ProgramState != ProgramState.Playing)
                    return null;

                var world = Current.Game?.World;
                var comp = LivingWorldComponent.Instance;
                return world != null && comp?.world == world && !comp.preparedForRemoval ? comp : null;
            }
        }
    }
}
