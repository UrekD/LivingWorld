using System;
using System.Collections.Generic;
using System.Linq;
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

        internal static WorldObject Holding(Pawn pawn)
        {
            if (!Active || OutpostType.GetProperty("AllPawns") is not { } occupants) return null;
            return Outposts().FirstOrDefault(o => occupants.GetValue(o) is IEnumerable<Pawn> people && people.Contains(pawn));
        }

        internal static void Init(Harmony harmony)
        {
            if (!Active) return;
            var assembly = OutpostType.Assembly;
            if (assembly.GetType("Outposts.Utils")?.GetMethod("CanAddPawn") is not { } admission) return;
            harmony.Patch(admission, postfix: new HarmonyMethod(typeof(OutpostsCompat), nameof(CheckGuest)));
            // The pod action ignores a failed AddPawn. Refuse at launch and let the game redirect a flight already under way.
            Type pods = assembly.GetType("Outposts.TransportPodsArrivalAction_AddToOutpost");
            if (pods?.GetMethod("GetFloatMenuOptions") is { } menu)
                harmony.Patch(menu, prefix: new HarmonyMethod(typeof(OutpostsCompat), nameof(PodMenu)));
            if (pods?.GetMethod("StillValid") is { } valid && valid.DeclaringType == pods)
                harmony.Patch(valid, postfix: new HarmonyMethod(typeof(OutpostsCompat), nameof(PodArrival)));
        }

        private static void CheckGuest(Pawn pawn, ref string reason, ref bool __result)
        {
            if (!__result || !Wards.IsGuest(pawn)) return;
            reason = "LW_Ward_NoOutpost".Translate().Resolve();
            __result = false;
        }

        private static bool HasGuest(IEnumerable<IThingHolder> pods) =>
            pods.Any(p => p.GetDirectlyHeldThings().OfType<Pawn>().Any(Wards.IsGuest));

        private static bool PodMenu(IEnumerable<IThingHolder> pods, ref IEnumerable<FloatMenuOption> __result)
        {
            if (!HasGuest(pods)) return true;
            __result = new[] { new FloatMenuOption("LW_Ward_NoOutpost".Translate().Resolve(), null) };
            return false;
        }

        private static void PodArrival(IEnumerable<IThingHolder> pods, ref FloatMenuAcceptanceReport __result)
        {
            if (HasGuest(pods)) __result = FloatMenuAcceptanceReport.WithFailReason("LW_Ward_NoOutpost".Translate().Resolve());
        }

        public static IEnumerable<WorldObject> Outposts()
        {
            if (!Active) yield break;
            foreach (WorldObject o in Find.WorldObjects.AllWorldObjects)
                if (!o.Destroyed && OutpostType.IsInstanceOfType(o)) yield return o;
        }
    }
}
