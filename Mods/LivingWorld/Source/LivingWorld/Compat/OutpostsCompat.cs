using System;
using System.Collections.Generic;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace LivingWorld
{
    /// <summary>
    /// Vanilla Outposts Expanded outposts never generate a map and are never raided; Living World only keeps their tile
    /// on the border map and founds no NPC town on or next to them. Detection by type name, no references.
    /// </summary>
    public static class OutpostsCompat
    {
        private static bool? active;
        private static Type outpostType;

        public static bool Active => active ??= ModLister.GetActiveModWithIdentifier("vanillaexpanded.outposts", ignorePostfix: true) != null && OutpostType != null;

        /// <summary>VEF's <c>Outposts.Outpost</c>, null when the framework part is missing.</summary>
        public static Type OutpostType => outpostType ??= AccessTools.TypeByName("Outposts.Outpost");

        public static bool IsOutpost(WorldObject o) => Active && o != null && OutpostType.IsInstanceOfType(o);

        public static IEnumerable<WorldObject> Outposts()
        {
            if (!Active) yield break;
            foreach (WorldObject o in Find.WorldObjects.AllWorldObjects)
                if (!o.Destroyed && OutpostType.IsInstanceOfType(o)) yield return o;
        }
    }
}
