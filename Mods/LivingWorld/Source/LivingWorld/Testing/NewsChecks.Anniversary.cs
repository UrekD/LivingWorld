using System.Linq;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace LivingWorld.Testing
{
    public static partial class NewsChecks
    {
        private static void Anniversary()
        {
            const int year = GenDate.TicksPerYear, landing = 800000;
            var page = new Page_Region();
            PlanetTile tile = Neighbourhood.Home?.Tile ?? PlanetTile.Invalid;
            PlanetLayer surface = Territory.LayerOf(tile);
            if (surface?.IsRootSurface != true) throw new System.InvalidOperationException("Anniversary fixture needs a surface home");
            var context = NewsRelevance.Build(tile);
            PlanetTile distant = Enumerable.Range(0, surface.TilesCount).Select(i => new PlanetTile(i, surface))
                .First(other => surface.ApproxDistanceInTiles(tile, other) > context.radius);
            float distance = surface.ApproxDistanceInTiles(tile, distant);
            ChronicleEntry Row(int id, int tick, string def, bool player = false, PlanetTile? place = null, string text = Mark) =>
                new() { id = id, ticksAbs = landing + tick, defName = def, involvesPlayer = player, tile = place ?? PlanetTile.Invalid, text = text };

            var colony = Row(1, 0, "LW_AidDelivered", player: true, place: tile);
            var fallback = Row(4, 11, "LW_SettlementGrew", place: tile);
            var nearby = Row(5, 11, "LW_SettlementGrew", place: tile);
            var world = Row(6, year - 1, "LW_SettlementCaptured", place: distant);
            var second = Row(8, year, "LW_SettlementCaptured", player: true);
            var log = new ChronicleLog { entries = { colony, Row(2, -1, "LW_SettlementCaptured", player: true),
                Row(3, 12, "LW_SettlementGrew", player: true), fallback, nearby, world,
                Row(7, 9, "LW_SettlementGrew", place: tile), second, Row(9, 2 * year, "LW_Unknown"),
                Row(10, 2 * year + 1, "LW_RemovedDefinition"), Row(11, 2 * year + 2, "LW_SettlementCaptured", text: " ") } };

            var random = Traverse.Create(typeof(Rand)).Property("StateCompressed");
            object Stamp() => (random.GetValue<ulong>(), Comp.chronicle, Chronicle.Revision, Fingerprint(Chronicle), Comp.IdHighWater,
                Comp.factionStates.Count, Find.LetterStack.LettersListForReading.Count, Find.TickManager.TicksGame, SimClock.TicksAbs, Follows.Revision);
            object before = Stamp();
            float real = UnityEngine.Time.realtimeSinceStartup;
            void Refresh(int ticks, float delay = 0f) => page.Refresh(log, ticks, real + delay, landing + ticks);
            Refresh(year - 1);
            Expect(page.anniversary == default, "anniversary: appeared before the first full year");
            Refresh(year);
            Expect(page.anniversary == (1, colony, nearby, world), "anniversary: Year 1 did not keep the same-layer event outside the radius in the world slot");
            Refresh(year);
            Expect(page.anniversary == (1, colony, nearby, world) && Equals(before, Stamp()), "anniversary: repeated read changed rows or live state");
            Refresh(2 * year - 1);
            Expect(page.anniversary == (1, colony, nearby, world), "anniversary: Year 1 expired before day 120");
            Refresh(2 * year);
            Expect(page.anniversary == (2, second, null, null), "anniversary: day 120 did not immediately switch to Year 2");
            Refresh(3 * year);
            Expect(page.anniversary == (3, null, null, null), "anniversary: blank, unknown or missing definitions filled a quiet year");
            Expect(Page_Region.SelectAnniversary(log, year, landing + year, new NewsRelevance.Context()) == (1, colony, null, world),
                "anniversary: no-home recap lost the world row or showed nearby news");
            world.tile = new PlanetTile(tile.tileId, int.MaxValue);
            Expect(Page_Region.SelectAnniversary(log, year, landing + year, context) == (1, colony, nearby, world),
                "anniversary: an invalid layer was counted as nearby");
            world.tile = distant;

            Refresh(year);
            // Reuse the same year, clock and log revision while the context rebuilt by Region changes.
            page.Rebuild(log, new NewsRelevance.Context { home = tile, radius = distance });
            Refresh(year);
            Expect(page.anniversary == (1, colony, world, null), "anniversary: a larger radius did not refresh the warm recap");
            page.Rebuild(log, context);
            Refresh(year);
            page.RefreshAnniversary(log, year, landing + year, real, new NewsRelevance.Context { home = distant, radius = context.radius });
            Expect(page.anniversary == (1, colony, world, nearby), "anniversary: moving the home tile did not refresh the warm recap");
            Refresh(year);
            log.entries.Remove(nearby);
            log.Revision++;
            Refresh(year, 1f);
            Expect(page.anniversary.nearby == fallback, "anniversary: pruning did not reveal the retained fallback");
            log = new ChronicleLog { Revision = log.Revision };
            Refresh(year, 1f);
            Expect(page.anniversary == (1, null, null, null), "anniversary: a replacement log reused the old rows");
            log.entries.Add(colony);
            log.Revision++;
            page.OnOpen();
            Refresh(year, 1f);
            Expect(page.anniversary == (1, colony, null, null), "anniversary: reopen did not refresh immediately");
        }
    }
}
