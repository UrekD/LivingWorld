using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace LivingWorld.Testing
{
    /// <summary>
    /// v0.4 4.3 D (§11 lane B): the D01 row and the reload-time reads of both D cases.
    ///
    /// The plan's D02 row (specs/followups.md:292 — identical local camps at 0×/1×/3×, StatRobbed +1, summary count +1,
    /// dated text, then expiry) is the suite's existing "D02" case (RobberyPaceMatrix) and is routed there already; this
    /// file owns D01 (specs/followups.md:291): the aggregate gate over the landed D1/D2 call-site and memory cases plus
    /// the raze control they leave out, and — per the §11 staging rules — absolute read times injected at day six and
    /// seven midnight over the robbery memory that rode the halfway save (rebound by ID after the reload).
    /// </summary>
    internal static partial class FollowupChecks
    {
        /// <summary>
        /// D01: the landed D1 (memory semantics) and D2 (TryAmbush call site) cases are clean — the positive witnesses ran
        /// — and a followed town that is razed keeps its robbery memory readable from the stored label (the key never
        /// dereferences the razed settlement; nothing crashes and nothing new is recorded).
        /// </summary>
        private static void D01Aggregate(F f)
        {
            Expect("D01", !problems.Any(p => p.StartsWith("D1:")), "a D1 constituent (robbery memory) reported a problem");
            Expect("D01", !problems.Any(p => p.StartsWith("D2:")), "a D2 constituent (robbery call site) reported a problem");
            List<PlanetTile> tiles = TilesNear(f, 2);
            if (tiles.Count < 2) throw new Skip("need two passable tiles within the camp radius");
            CompSettlementLife town = Town(f, f.facA, tiles[0], "D01 raze town");
            CompSettlementLife dest = Town(f, f.facB, tiles[1], "D01 dest");
            FollowKey key = Follow(f, town);
            int now = SimClock.TicksAbs;
            Follows.NoteRobbery(Merchants(f, town, dest, f.facA), now); // a real note through the production path
            Expect("D01", key.robberyDays is { Count: 1 } && key.robberyCounts is { Count: 1 }, "the staged robbery did not note");
            string before = Follows.RobberyLine(key, now);
            Expect("D01", before != null && before.Contains(town.Settlement.Label), $"the memory is not readable before the raze: {before}");
            town.Settlement.Destroy();
            string after = Follows.RobberyLine(key, now); // pure over the stored label: no settlement dereference, no crash
            Expect("D01", after != null && after == before, $"razing the town changed the robbery line: [{before}] -> [{after}]");
            Expect("D01", Follows.Is(FollowKind.Town, town.Settlement.ID), "the raze removed the follow key (the memory must stay with the key)");
            // The cleaner (Clean) unfollows the key and gives the towns back.
        }

        /// <summary>
        /// v0.4 X: the robbery display gate. With the setting OFF the reader hides the line and the Region page attaches
        /// no summary under the followed row; with it ON the same memory paints again. The note above recorded through
        /// the ungated production path, so the hidden data is exactly the data a later ON would show.
        /// </summary>
        private static void RobberyDisplayGate(F f)
        {
            List<PlanetTile> tiles = TilesNear(f, 2);
            if (tiles.Count < 2) throw new Skip("need two passable tiles within the camp radius");
            CompSettlementLife town = Town(f, f.facA, tiles[0], "Gate town");
            CompSettlementLife dest = Town(f, f.facB, tiles[1], "Gate dest");
            FollowKey key = Follow(f, town);
            Follows.NoteRobbery(Merchants(f, town, dest, f.facA), SimClock.TicksAbs); // recorded while the plan holds the display ON
            string line = Follows.RobberyLine(key, SimClock.TicksAbs);
            Expect("D3", line != null && line.Contains(town.Settlement.Label), $"the staged robbery produced no line with the display on: {line}");
            var page = new Page_Region();
            page.Rebuild(f.comp.chronicle);
            Text.Font = GameFont.Small;
            const float width = 500f;
            bool was = LivingWorldMod.Stored.showRobberyReports;
            try
            {
                LivingWorldMod.Stored.showRobberyReports = false;
                Expect("D3", Follows.RobberyLine(key, SimClock.TicksAbs) == null, "the robbery line is still shown with the setting off");
                page.BuildRobberies(width);
                Page_Region.FollowRow row = page.followRows.FirstOrDefault(r => r.key.kind == FollowKind.Town && r.key.id == town.Settlement.ID);
                Expect("D3", row != null && !page.HasAttachedSummary(row), "the robbery summary is attached under the row with the setting off");
                LivingWorldMod.Stored.showRobberyReports = true;
                Expect("D3", Follows.RobberyLine(key, SimClock.TicksAbs) == line, "the robbery line changed when the setting came back on");
                page.BuildRobberies(width);
                Expect("D3", page.HasAttachedSummary(row), "the robbery summary is not attached with the setting on");
            }
            finally { LivingWorldMod.Stored.showRobberyReports = was; }
        }

        /// <summary>
        /// D01 on the reload half: the marker town's robbery memory that rode the halfway save, rebound by ID, read at the
        /// §11 absolute times — noon of the newest staged day and midnight of the six days after it (the window edge: still
        /// shown) and seven days after it (expired: hidden). Pure reads of injected ticksAbs; no clock is moved.
        /// </summary>
        private static void D01AfterReload()
        {
            if (markerTown == null || markerRobberyDays == null) return; // Mark skipped; R1 reports it
            FollowKey mk = LivingWorldComponent.Instance.followed.Find(k => k.kind == FollowKind.Town && k.id == markerTown.Settlement.ID);
            if (mk == null) return; // R1 already failed on it
            if (mk.robberyDays == null || mk.robberyCounts.Count == 0)
            {
                Expect("D01", false, "the survived robbery memory is empty at the absolute reads");
                return;
            }
            int latest = mk.robberyDays[^1];
            long total = 0;
            for (int i = 0; i < mk.robberyDays.Count; i++)
            {
                int day = mk.robberyDays[i];
                if (day >= latest - 6) total += mk.robberyCounts[i];
            }
            int noon = (int)((long)latest * GenDate.TicksPerDay + GenDate.TicksPerDay / 2);
            string line = Follows.RobberyLine(mk, noon);
            Expect("D01", line != null && line.Contains(total.ToString()),
                $"the memory at noon of its newest day does not tell the total {total}: {line}");
            int edge = (latest + 6) * GenDate.TicksPerDay; // midnight six days on: the last visible day
            Expect("D01", Follows.RobberyLine(mk, edge) != null, $"the memory expired early at the window edge (day {latest + 6})");
            int past = (latest + 7) * GenDate.TicksPerDay; // midnight seven days on: expired
            Expect("D01", Follows.RobberyLine(mk, past) == null, $"the memory is still shown seven days on: {Follows.RobberyLine(mk, past)}");
            Log.Message($"{T}D01 reload reads: ok (latest day {latest}, total {total})");
        }
    }
}