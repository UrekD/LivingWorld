using System;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace LivingWorld
{
    /// <summary>
    /// Empire Refactored (Matathias.Empire, 1.6 + 1.7) player colonies: world settlements of the class
    /// <c>FactionColonies.WorldSettlementFC</c> (a <see cref="Settlement"/> subclass) owned by the <c>PColony</c> faction.
    /// Those colonies run on the mod's own settlement system; Living World leaves them alone: no simulation, no territory
    /// claim, no war, siege, capture, tribute or party target, no town list entry, no town UI. One predicate
    /// (<see cref="IsForeignManagedColony"/>) gates every entry point that enumerates or targets settlements. The class is
    /// resolved by name once and cached, so a world without the mod pays a single null check per settlement afterwards,
    /// nothing is read from or written to the save for these objects, and removing the mod changes nothing. This assembly
    /// never declares a type under Empire's real class name (review R1): the checks inject a uniquely named fixture
    /// through <see cref="InjectedColonyClass"/> instead.
    /// </summary>
    public static class EmpireCompat
    {
        private const string ColonyClass = "FactionColonies.WorldSettlementFC";
        private const string ColonyFactionDef = "PColony";
        private static Type colonyClass;
        private static bool colonyClassProbed;

        /// <summary>
        /// Test seam (review R1): the compatibility checks inject a uniquely named fixture type in place of the real
        /// class, so the type branch stays testable while the shipping assembly declares nothing under Empire's type
        /// name. Internal to this assembly and cleared when the checks finish; never set in play.
        /// </summary>
        internal static Type InjectedColonyClass;
        internal static Type InjectedCaptureTracker;

        // Empire approves a raze only for the nested defeat check. A capture stays pending until map removal.
        internal static bool ApprovedDefeat(PlanetTile tile)
        {
            Type tracker = InjectedCaptureTracker ?? ColonyClassType?.Assembly.GetType("FactionColonies.SettlementCaptureTracker");
            if (tracker == null) return false;
            return (tracker.GetField("razeApproved")?.GetValue(null) is System.Collections.Generic.HashSet<PlanetTile> razes && razes.Contains(tile))
                || tracker.GetMethod("HasPendingCapture", new[] { typeof(PlanetTile) })?.Invoke(null, new object[] { tile }) is true;
        }

        /// <summary>Empire's colony class, resolved once by name; null when the mod (or its class) is absent.</summary>
        public static Type ColonyClassType
        {
            get
            {
                if (InjectedColonyClass != null) return InjectedColonyClass;
                if (!colonyClassProbed)
                {
                    colonyClass = AccessTools.TypeByName(ColonyClass);
                    colonyClassProbed = true;
                }
                return colonyClass;
            }
        }

        /// <summary>The faction def name every Empire player colony belongs to.</summary>
        public static bool IsForeignFaction(Faction f) => f != null && f.def != null && f.def.defName == ColonyFactionDef;

        /// <summary>
        /// Whether <paramref name="s"/> is an Empire Refactored player colony: by its class, or by its faction's def name
        /// (the two branches cover a mod update that renames either one; the class branch sees the fixture the checks
        /// inject, and the real class when Empire is loaded).
        /// </summary>
        public static bool IsForeignManagedColony(Settlement s)
        {
            if (s == null) return false;
            Type colony = ColonyClassType;
            if (colony != null && colony.IsInstanceOfType(s)) return true;
            return IsForeignFaction(s.Faction);
        }

        /// <summary>
        /// Whether a world object def builds Empire player colonies; the comp injector skips such defs, so they carry no LW
        /// comp, inspect tab or gizmos. Matches by the resolved class and by class name, so the real class is recognised
        /// even while a fixture is injected and a mod update renames one of the two.
        /// </summary>
        public static bool IsColonyWorldObjectDef(WorldObjectDef def)
        {
            Type cls = def?.worldObjectClass;
            if (cls == null) return false;
            Type colony = ColonyClassType;
            if (colony != null && colony.IsAssignableFrom(cls)) return true;
            return cls.FullName == ColonyClass;
        }
    }
}