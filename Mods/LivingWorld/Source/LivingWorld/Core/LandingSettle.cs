using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using Verse;

namespace LivingWorld
{
    /// <summary>What a history that ran on the site page still owes the landing. It was dated from a fixed base
    /// (<see cref="SimClock.LandingBaseTicksAbs"/>), so the past never depends on the tile picked first; here, once the landing tile
    /// and the ideoligion are chosen and before the map is made, its dates move to the colony's own clock.</summary>
    [HarmonyPatch]
    internal static class LandingSettle
    {
        /// <summary>The ticks the last landing moved the past by (null: none did), for the checks.</summary>
        internal static int? LastShift;

        // The game's own guards: a refused InitNewGame lands nothing.
        [HarmonyPrefix, HarmonyPatch(typeof(Game), nameof(Game.InitNewGame))]
        private static void BeforeLanding(Game __instance)
        {
            if (SimClock.LandingBase == null || __instance.Maps.Any() || __instance.InitData == null) return;
            try
            {
                Settle(LivingWorldComponent.Instance, GenTicks.ConfiguredTicksAbsAtGameStart);
            }
            catch (System.Exception e)
            {
                LWLog.Error($"[LivingWorld:prelanding] the past could not be settled at the landing ({e.GetBaseException().Message}); its dates may not match the colony's");
            }
        }

        [HarmonyPostfix, HarmonyPatch(typeof(Game), nameof(Game.InitNewGame))]
        private static void AfterLanding()
        {
            try
            {
                ChoiceLetter_FirstRun.Notify_Landed();
            }
            catch (System.Exception e)
            {
                LWLog.Warning("welcome letter: " + e);
            }
        }

        /// <summary>Moves the past to <paramref name="startAbs"/>, the tick the colony starts at, and takes back the faith part when
        /// the player chose the classic mode after it had run, or chose it and left it again: its ideoligions are gone either way.</summary>
        internal static void Settle(LivingWorldComponent comp, int startAbs)
        {
            WorldHistory.ReplayStop(); // no recorded picture and no panel goes along to the colony
            LandingHistory.LandAnyway = null;
            int from = SimClock.LandingBase ?? startAbs, shift = startAbs - from;
            SimClock.LeaveLandingBase(shift);
            LastShift = shift;
            if (comp == null) return;
            MoveDates(comp, from, shift);
            if (ModsConfig.IdeologyActive && (Find.IdeoManager.classicMode || Faiths.AllGone(comp))) Faiths.ForgetHistory(comp);
            LWLog.Message($"[LivingWorld:prelanding] the past is dated from the landing: {shift} ticks later");
        }

        /// <summary>A history that ran with the colony's map there (the site page did not run it) is over or was given up: its dates move to the
        /// colony's clock. Nothing to do on the site page, where <see cref="Settle"/> does it at the landing.</summary>
        internal static void SettleLive(LivingWorldComponent comp)
        {
            if (SimClock.LandingBase is not { } from || Current.Game == null || Find.Maps.Count == 0) return;
            int shift = GenTicks.TicksAbs - from;
            SimClock.LeaveLandingBase(shift);
            LastShift = shift;
            if (comp != null) MoveDates(comp, from, shift);
        }

        /// <summary>Every absolute date a history writes. Stamps of <see cref="SimClock.Now"/> are game ticks and stay; the years
        /// of the world's ages stay too, being written on a year's first day while the shift is always under a year.</summary>
        private static void MoveDates(LivingWorldComponent comp, int from, int shift)
        {
            if (shift == 0) return;
            comp.chronicle.MoveDates(shift);
            Why.MoveDates(comp, shift);
            // A fallen faction's year is its Fall record's (written together): matched before the record moves.
            var falls = new List<(FactionState fs, LegendRecord fall)>();
            foreach (FactionState fs in comp.factionStates)
                if (fs.retiredYear >= 0 && comp.legends.FindLast(r => r.kind == LegendKind.Fall && r.factionA == fs.factionId && r.year == fs.retiredYear) is LegendRecord fall)
                    falls.Add((fs, fall));
            foreach (LegendRecord r in comp.legends) r.MoveDate(from, shift);
            foreach ((FactionState fs, LegendRecord fall) in falls) fs.retiredYear = fall.year;
        }
    }
}
