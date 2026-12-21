using System;
using System.Linq;
using Verse;

namespace LivingWorld
{
    /// <summary>
    /// The RimHUD "Living World" widget value (Defs/Compat/RimHUD.xml; the CustomValueDef only exists when RimHUD is
    /// active): the inspect pane's first non-blank extra line, the whole as tooltip. RimHUD binds by this exact return type; no reference.
    /// </summary>
    public static class RimHudCompat
    {
        public static (string label, string value, Func<string> tooltip, Action onHover, Action onClick) GetParameters(Pawn pawn)
        {
            try
            {
                string all = pawn == null ? null : PawnInspect.ExtraLines(pawn);
                if (all.NullOrEmpty()) return (null, null, null, null, null);
                string first = all.Split('\n').Select(l => l.Trim()).FirstOrDefault(l => l.Length > 0);
                if (first == null) return (null, null, null, null, null);
                return ("Living World", first, () => all, null, null);
            }
            catch (Exception e)
            {
                LWLog.ErrorOnce("RimHUD value: " + e, 0x4c57_1002);
                return (null, null, null, null, null);
            }
        }
    }
}
