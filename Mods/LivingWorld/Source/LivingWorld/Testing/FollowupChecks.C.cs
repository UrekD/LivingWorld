using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace LivingWorld.Testing
{
    /// <summary>
    /// Plan "followups", specs/v04-plan.md §11 lane A: C01 the siege-emphasis click logic — a genuine relevant siege
    /// rechecked at click (live band accepted; stale, camp and clearing rejected), the arming gate (selection, ID,
    /// deadline) and the emphasis binding on a fresh overlay. The painted ring, its geometry comparison and the
    /// sample-backed paint are MovementChecks Case 7 under the movement plan (cross-referenced from the case log).
    /// C02 (courier rows) is provisional per §9/§10 and stays a loud SKIP while the courier P0 stands failed.
    /// </summary>
    internal static partial class FollowupChecks
    {
        /// <summary>C01: the click path rechecks the exact live registered selectable party and rejects stale, camp and
        /// clearing targets; the arm gate needs the selection, the ID and the four-second deadline; the binding itself
        /// paints nothing without a sample (the geometry side lives in the movement plan).</summary>
        private static void SiegeEmphasisLogic(F f)
        {
            List<PlanetTile> tiles = TilesNear(f, 3);
            if (tiles.Count < 3) throw new Skip("need three passable tiles within the camp radius");
            CompSettlementLife town = Town(f, f.facA, tiles[0], "C01 town");
            CompSettlementLife origin = Town(f, f.facB, tiles[1], "C01 origin");
            Faction enemy = Find.FactionManager.AllFactionsListForReading.FirstOrDefault(x =>
                !x.Hidden && !x.defeated && FactionState.IsSimulated(x) && x.HostileTo(f.facA));
            if (enemy == null) throw new Skip("no hostile simulated faction to besiege the town");
            if (Find.WorldSelector == null) throw new Skip("no world selector to select the band with");
            var trib = new TributaryRecord { settlementId = town.Settlement.ID, state = TributaryState.Held, townName = town.Settlement.Label };
            f.comp.tributaries.Add(trib); // the town counts as held, so the band is a genuinely relevant siege row
            try
            {
                WorldParty band = WorldParty.Launch(LWPartyDefOf.LW_WarBand, enemy, origin.Settlement, town.Settlement);
                f.made.Add(band);
                band.siegeUntilTick = Now + 10 * GenDate.TicksPerDay;
                band.siegeFactionId = f.facA.loadID;
                // Positive first: the live band is a public march and the recheck accepts exactly it.
                Expect("C01", OpenMatters.ShowMarch(band), "the besieging band is not a public march");
                var matter = new Matter { kind = MatterKind.Siege, sortId = band.ID, target = new GlobalTargetInfo(band) };
                Expect("C01", MovementOverlay.SiegeRowCurrent(matter, Now) == band, "the recheck rejected the live registered band");
                // Negative controls: a stale ID, a camp and a clearing all back nothing.
                Expect("C01", MovementOverlay.SiegeRowCurrent(new Matter { kind = MatterKind.Siege, sortId = band.ID + 1, target = matter.target }, Now) == null,
                    "a stale id was accepted");
                WorldParty camp = Camp(f, f.facB, origin, tiles[2]); // a standing camp of the pirate faction on the tile
                Expect("C01", MovementOverlay.SiegeRowCurrent(new Matter { kind = MatterKind.Siege, sortId = camp.ID, target = new GlobalTargetInfo(camp) }, Now) == null,
                    "a camp was accepted");
                WorldParty clear = WorldParty.Launch(LWPartyDefOf.LW_WarBand, enemy, origin.Settlement, null, tiles[2]);
                f.made.Add(clear);
                clear.mission = Camps.ClearCamp;
                Expect("C01", MovementOverlay.SiegeRowCurrent(new Matter { kind = MatterKind.Siege, sortId = clear.ID, target = new GlobalTargetInfo(clear) }, Now) == null,
                    "a clearing was accepted");
                // The arming gate: selection, ID and the deadline, injected as arguments.
                Find.WorldSelector.Select(band, playSound: false);
                Expect("C01", MovementOverlay.ArmSelected(band, band.ID, Now, Now + MovementOverlay.HighlightSeconds),
                    "the selected live band inside the deadline does not arm");
                Expect("C01", !MovementOverlay.ArmSelected(band, band.ID, Now + MovementOverlay.HighlightSeconds + 1, Now + MovementOverlay.HighlightSeconds),
                    "an expired deadline armed");
                Expect("C01", !MovementOverlay.ArmSelected(band, band.ID + 1, Now, Now + MovementOverlay.HighlightSeconds),
                    "a wrong id armed");
                Find.WorldSelector.ClearSelection();
                Expect("C01", !MovementOverlay.ArmSelected(band, band.ID, Now, Now + MovementOverlay.HighlightSeconds),
                    "a deselected band armed");
                // The binding on a fresh overlay: nothing paints without a sample (the painted ring and its geometry
                // comparison are MovementChecks Case 7, movement plan).
                var s = new MovementOverlay();
                s.Highlight(band, 0);
                MovementGate gate = s.ReadGate(Find.WorldGrid.Surface, true);
                Expect("C01", s.PaintedIndex == -1 && s.HighlightedIndex(gate, 1) == -1,
                    "an unsampled overlay painted the emphasis");
                s.Highlight(null, 2);
                Expect("C01", s.PaintedIndex == -1, "clearing the focus painted something");
            }
            finally
            {
                f.comp.tributaries.Remove(trib);
                Find.WorldSelector.ClearSelection();
            }
            Log.Message($"{T}C01: the painted ring, geometry comparison and sample-backed paint are covered by MovementChecks Case 7 (movement plan)");
        }

        /// <summary>C02 stays provisional: the courier feature failed its P0 gate, so there is no courier row to check.</summary>
        private static void CourierRows(F f)
        {
            throw new Skip("courier rows are provisional (specs/followups.md C2/E2: the independent courier gate, merged production code and a reviewed addendum are required before either part starts; the gate stands failed — specs/roadmap-2027.md:67, courier P0: 64.8523 surviving days, eight raids, zero usable quotes, no asks); rerun only after the gate and a reviewed addendum");
        }
    }
}