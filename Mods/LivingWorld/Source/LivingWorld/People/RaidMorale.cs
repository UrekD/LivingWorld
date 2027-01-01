using System.Collections.Generic;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;
using Verse.AI.Group;

namespace LivingWorld
{
    /// <summary>
    /// Raiders' resolve follows the world: vanilla lets an attacking group flee once a share of it is lost
    /// (Trigger_FractionPawnsLost on the panic-flee transitions Lord adds to every NPC lord). We scale that share when
    /// the raid's lord is made: war-weary factions and men whose home town has fallen break sooner, a ruler's sworn
    /// vengeance on the colony makes them hold on longer. No AI patches; the graph is the vanilla one.
    /// </summary>
    public static class RaidMorale
    {
        private static readonly AccessTools.FieldRef<Trigger_FractionPawnsLost, float> FractionRef =
            AccessTools.FieldRefAccess<Trigger_FractionPawnsLost, float>("fraction");

        /// <summary>Absolute-tick day of the last morale message per faction: the faction card already shows the state, so the message
        /// is said at most once per faction and day (display throttle, transient).</summary>
        private static readonly Dictionary<int, int> moraleSaidDay = new Dictionary<int, int>();

        /// <summary>Forgets which factions were told today: the throttle is display state, nothing is saved.</summary>
        internal static void Reset() => moraleSaidDay.Clear();

        /// <summary>Tests: records this faction as told on today's absolute day.</summary>
        internal static void Test_Say(int factionLoadId) => moraleSaidDay[factionLoadId] = Find.TickManager.TicksAbs / GenDate.TicksPerDay;

        /// <summary>Tests: whether this faction is recorded as told today.</summary>
        internal static bool Test_Said(int factionLoadId) => moraleSaidDay.ContainsKey(factionLoadId);

        public static void Notify_RaidLordMade(Lord lord, IncidentContext ctx)
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            FactionState fs = comp.StateFor(lord.faction);
            if (fs == null || lord.Graph == null) return;
            float factor = 1f - 0.5f * fs.warWeariness;
            bool homeLost = LivingWorldComponent.WorldObjectById(ctx.originId) is not Settlement home || home.Destroyed || home.Faction != lord.faction;
            if (homeLost) factor *= 0.7f;
            bool sworn = fs.goal == RulerGoalKind.Avenge && fs.GoalAgainst(Faction.OfPlayer) && LivingWorldMod.Settings.AddsDanger;
            if (sworn) factor *= 1.3f;
            if (Mathf.Abs(factor - 1f) < 0.05f) return;
            int changed = Scale(lord, factor);
            if (changed == 0) return;
            ctx.lw_moraleFactor = factor;
            if (Testing.AutoTest.Active) LWLog.Message($"[raid morale] {lord.faction.Name}: flee threshold ×{factor:F2} (weariness {fs.warWeariness:F2}, home lost {homeLost}, sworn {sworn}) on {changed} transitions");
            string key = sworn ? "LW_RaidersSworn" : homeLost ? "LW_RaidersHomeLost" : factor < 1f ? "LW_RaidersWeary" : null;
            if (key != null)
            {
                int day = Find.TickManager.TicksAbs / GenDate.TicksPerDay;
                if (!moraleSaidDay.TryGetValue(lord.faction.loadID, out int said) || said != day)
                {
                    moraleSaidDay[lord.faction.loadID] = day;
                    MessageLines.Send(key.Translate(lord.faction.NameColored), new LookTargets(lord.ownedPawns), MessageTypeDefOf.NeutralEvent, historical: false);
                }
            }
        }

        /// <summary>The game builds the lord's graph anew on a load, with its own share: the raid keeps the resolve it came with.</summary>
        internal static void Restore(Lord lord, IncidentContext ctx)
        {
            if (ctx.lw_moraleFactor != 1f && lord.Graph != null) Scale(lord, ctx.lw_moraleFactor);
        }

        private static int Scale(Lord lord, float factor)
        {
            int changed = 0;
            foreach (Transition t in lord.Graph.transitions)
            {
                if (t.target is not LordToil_PanicFlee) continue;
                foreach (Trigger trigger in t.triggers)
                    if (trigger is Trigger_FractionPawnsLost lost)
                    {
                        FractionRef(lost) = Mathf.Clamp(FractionRef(lost) * factor, 0.15f, 0.95f);
                        changed++;
                    }
            }
            return changed;
        }
    }
}
