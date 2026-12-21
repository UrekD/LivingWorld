using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace LivingWorld.Testing
{
    public static partial class UiTour
    {
        // The bandit camp step: the camp a pirate band set up near the colony, a caravan of the colony beside it with the gizmo to attack
        // it; gone again in the next step.
        private static WorldParty campBand;
        private static Caravan campCaravan;
        private static ChronicleLog.State campChronicle;

        [HarmonyPatch(typeof(UiTour), nameof(Build))]
        private static class CampsTour
        {
            private static bool Prepare() =>
                (GenCommandLine.TryGetCommandLineArg("livingworld-plan", out string plan) && !plan.NullOrEmpty()
                    ? plan : Environment.GetEnvironmentVariable("LIVINGWORLD_PLAN")) == "uitour";

            private static void Postfix(bool __runOriginal)
            {
                if (!__runOriginal) return;
                int at = steps.FindIndex(s => s.name == "world-siege-tab");
                if (at < 0 || at + 1 >= steps.Count) return;
                steps.Insert(at + 1, ("world-bandit-camp", CampShot));
                // The insert is before the trace range, so every later step (invite included) moves up by one: the window moves with it.
                if (at + 1 < firstTraceStep)
                {
                    firstTraceStep++;
                    endTraceStep++;
                }
                var next = steps[at + 2];
                steps[at + 2] = (next.name, () =>
                {
                    CleanUpCamp();
                    next.action();
                });
            }
        }

        private static void CampShot()
        {
            CleanUpCamp();
            Find.WindowStack.TryRemove(typeof(FloatMenu), doCloseSound: false);
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            Map home = Find.AnyPlayerHomeMap;
            if (!Camps.Enabled || !LivingWorldMod.Settings.worldParties || home == null)
            {
                Log.Message("[LivingWorld:ui] bandit camp: camps or world parties are off, step skipped");
                return;
            }
            PlanetLayer surface = Find.WorldGrid.Surface;
            CompSettlementLife town = comp.factionStates.Where(fs => fs.faction != null && Camps.Eligible(fs.faction))
                .SelectMany(fs => fs.settlements.Where(s => s.Active && s.Settlement.Spawned && s.Settlement.Faction == fs.faction && s.Settlement.Tile.Layer == surface))
                .OrderBy(s => Find.WorldGrid.ApproxDistanceInTiles(s.Settlement.Tile, home.Tile)).FirstOrDefault();
            var pool = new List<PlanetTile>();
            Territory.PassableWithin(home.Tile, 8, pool);
            PlanetTile tile = pool.Where(t => t != home.Tile && Camps.TileOk(t) && Find.WorldGrid.ApproxDistanceInTiles(t, home.Tile) >= 2f)
                .OrderBy(t => Find.WorldGrid.ApproxDistanceInTiles(t, home.Tile)).ThenBy(t => t.tileId).FirstOrDefault();
            if (town == null || !tile.Valid)
            {
                Log.Message($"[LivingWorld:ui] bandit camp: no pirate town ({town != null}) or no tile for a camp near the colony ({tile.Valid}), step skipped");
                return;
            }
            campChronicle = comp.chronicle.Snapshot();
            WorldParty band = WorldParty.Launch(LWPartyDefOf.LW_WarBand, town.Settlement.Faction, town.Settlement, null, tile);
            campBand = band;
            band.mission = Camps.Camp;
            band.strength = band.strengthPaid = 100f;
            band.Tile = tile;
            Camps.Begin(band);
            if (!band.Camping)
            {
                Log.Error($"[LivingWorld] ui tour: the bandit camp did not set up on tile {tile.tileId}");
                return;
            }
            var pawns = new List<Pawn>();
            for (int i = 0; i < 5 && (pawns.Count < 2 || !pawns.Any(p => !p.WorkTagIsDisabled(WorkTags.Violent))); i++)
            {
                Pawn p = RoadChecks.TempColonist();
                if (p != null) pawns.Add(p);
            }
            if (pawns.Count == 0)
            {
                Log.Error("[LivingWorld] ui tour: bandit camp: no colonist to send to the camp");
                return;
            }
            campCaravan = RoadChecks.MakeCaravan(band.Tile, pawns.ToArray());
            Find.WorldSelector.ClearSelection();
            CameraJumper.TryShowWorld();
            CameraJumper.TryJumpAndSelect(campCaravan);
            List<Command_Action> gizmos = campCaravan.GetComponent<CompSiegeRelief>()?.GetGizmos().OfType<Command_Action>().ToList() ?? new List<Command_Action>();
            Command_Action gizmo = gizmos.FirstOrDefault(g => g.defaultLabel == "LW_Camp_Gizmo".Translate().Resolve());
            string state = gizmo == null ? "missing" + (gizmos.Count > 0 ? $" (offered: {string.Join(" | ", gizmos.Select(g => g.defaultLabel))})" : "") : gizmo.Disabled ? "disabled: " + gizmo.disabledReason : gizmo.defaultLabel;
            Log.Message($"[LivingWorld:ui] bandit camp: {Camps.InspectLine(band)}; gizmo: {state}");
            if (gizmo == null || gizmo.Disabled) Log.Error($"[LivingWorld] ui tour: the bandit camp gizmo of the caravan on the camp is {state}");
        }

        private static void CleanUpCamp()
        {
            try
            {
                if (campCaravan != null)
                {
                    Find.WorldSelector.ClearSelection();
                    RoadChecks.DisposeCaravan(campCaravan);
                }
                if (campBand != null && !campBand.Destroyed) campBand.Destroy();
                if (campChronicle != null) LivingWorldComponent.Instance.chronicle.Restore(campChronicle);
            }
            catch (Exception e)
            {
                Log.Error($"[LivingWorld] ui tour bandit camp clean-up failed: {e}");
            }
            finally
            {
                campCaravan = null;
                campBand = null;
                campChronicle = null;
            }
        }
    }
}
