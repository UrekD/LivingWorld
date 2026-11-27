using System;
using System.Linq;
using Verse;

namespace LivingWorld
{
    /// <summary>
    /// The value RimHUD shows for the "Living World" widget (<c>Defs/Compat/RimHUD.xml</c>, a <c>RimHUD.CustomValueDef</c> that only exists when RimHUD is active): a visitor's origin and story, the
    /// first non-blank line of the inspect pane's extra lines, with the whole of it as the tooltip. RimHUD binds <see cref="GetParameters"/> by this exact return type; no reference to its assembly.
    /// A pawn the pane says nothing about gives nulls, which RimHUD draws as nothing.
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
