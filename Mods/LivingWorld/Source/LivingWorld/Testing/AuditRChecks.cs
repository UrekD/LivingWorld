using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace LivingWorld.Testing;

public static partial class RoadChecks
{
    [HarmonyPatch(typeof(RoadChecks), nameof(Register))]
    private static class AuditRChecks
    {
        private static void Postfix()
        {
            if (AutoTest.Plan != "normal") return;
            Log.Message("[LivingWorld:test] auditR registered R1 normal");
            AutoTest.Checks.Insert(0, Run);
        }

        private static IEnumerable<string> Run()
        {
            var c = LivingWorldComponent.Instance;
            var surface = Roads.Surface();
            var pair = c.activeSettlements.Where(t => t.Active).GroupBy(t => t.Settlement.Faction).FirstOrDefault(g => g.Count() >= 2);
            if (pair == null || !FindChain(surface, 6, out var tiles) || Scribe.mode != LoadSaveMode.Inactive)
                return new[] { "auditR R1 SKIP needs two friendly towns, six bare tiles and inactive Scribe" };

            var bad = new List<string>();
            var fs = c.ExistingStateFor(pair.Key);
            var prior = (c.roadState, c.chronicle, fs.treasury, c.IdHighWater);
            var stats = (Roads.StatEdgesLaid, Roads.StatEdgesDegraded, Roads.StatRoutesFinished, Roads.StatRoutesAbandoned, Roads.StatPlayerEdges);
            var drawing = new[] { "<Version>k__BackingField", "redrawPending", "redrawUrgent" }
                .Select(name => AccessTools.Field(typeof(Roads), name)).ToDictionary(field => field, field => field.GetValue(null));
            int runs = 0, loads = 0;
            Rand.PushState();
            try
            {
                c.chronicle = new ChronicleLog();
                foreach (string scenario in new[] { "live", "Finished", "Open", "Blocked" })
                {
                    Guard(bad, "auditR R1 " + scenario, () =>
                    {
                        try
                        {
                            CheckRoute(c, fs, pair.First().Settlement.ID, pair.Last().Settlement.ID, tiles, scenario, bad, ref loads);
                            runs++;
                        }
                        finally
                        {
                            for (int i = 1; i < tiles.Count; i++) Roads.RestoreLink(tiles[i - 1], tiles[i], null);
                        }
                    });
                }
            }
            finally
            {
                c.roadState = prior.roadState;
                c.chronicle = prior.chronicle;
                fs.treasury = prior.treasury;
                AccessTools.Field(typeof(LivingWorldComponent), "nextId").SetValue(c, prior.IdHighWater);
                (Roads.StatEdgesLaid, Roads.StatEdgesDegraded, Roads.StatRoutesFinished, Roads.StatRoutesAbandoned, Roads.StatPlayerEdges) = stats;
                foreach (var field in drawing) field.Key.SetValue(null, field.Value);
                Rand.PopState();
            }
            Log.Message($"[LivingWorld:test] auditR R1 cases={runs}/4 reloads={loads}/12 errors={bad.Count}");
            if (runs != 4 || loads != 12) bad.Add("auditR R1 incomplete coverage");
            return bad;
        }

        private static RoadState Reload(RoadState state, bool legacy = false)
        {
            string path = Path.GetTempFileName();
            try
            {
                Scribe.saver.InitSaving(path, "Block");
                try { Scribe_Deep.Look(ref state, "roads"); }
                finally { Scribe.saver.FinalizeSaving(); }
                RoadState loaded = null;
                Scribe.loader.InitLoading(path);
                try { Scribe_Deep.Look(ref loaded, "roads"); }
                finally { Scribe.loader.FinalizeLoading(); }
                // Simulate the version read by B before it raises the world schema.
                loaded.migrateClaims = legacy;
                // B invokes this after indexing. A second call must not change anything.
                Roads.ReconcileClaims(loaded);
                Roads.ReconcileClaims(loaded);
                return loaded;
            }
            finally { File.Delete(path); }
        }

        private static void CheckRoute(LivingWorldComponent c, FactionState fs, int builder, int other, List<int> t,
            string scenario, List<string> bad, ref int loads)
        {
            void Check(bool ok, string why)
            {
                if (!ok) bad.Add($"auditR R1 {scenario}: {why}");
            }

            var st = c.roadState = new RoadState();
            RoadDef dirt = LWRoadDefOf.DirtRoad, stone = LWRoadDefOf.StoneRoad;
            long shared = Roads.EdgeKey(t[0], t[1]), paid = Roads.EdgeKey(t[1], t[2]);
            RoadRoute Route(int id, params int[] path)
            {
                var r = new RoadRoute { id = id, builderId = builder, otherId = other, factionId = fs.factionId,
                    def = dirt.defName, tiles = path.ToList() };
                st.Add(r);
                return r;
            }
            var a = Route(1, t[0], t[1]);
            a.state = RouteState.Finished;
            a.next = a.changed = 1;
            a.condition = 0f;
            Check(Roads.LaySegment(t[0], t[1], dirt, a.id) == LayResult.Changed, "A did not lay its edge");
            a.otherId = -1; // The endpoint is gone. B's two towns are still live.
            var free = Route(2, t[1], t[0]);
            Roads.StepOneRoute(c, free);
            Check(st.Route(2) == null && free.claimed.Count == 0 && !st.Edge(shared).claims.Contains(2), "free route was retained");

            var unpaid = Route(8, t[0], t[1], t[2]);
            fs.treasury = Tuning.T.roadTreasuryReserve;
            Roads.StepOneRoute(c, unpaid);
            Check(unpaid.state == RouteState.Blocked && unpaid.changed == 0 && unpaid.claimed.Contains(shared), "free prefix failed to block");
            unpaid.blockedSince = SimClock.Now - Tuning.T.roadBlockedDaysToAbandon * GenDate.TicksPerDay;
            Roads.StepOneRoute(c, unpaid);
            Check(st.Route(8) == null && unpaid.claimed.Count == 0 && !st.Edge(shared).claims.Contains(8), "unpaid abandoned sharer retained");
            if (st.Route(8) != null) st.Drop(unpaid); // isolate later checks even on a failed abandonment

            // Audit round 2: while a blocked unpaid route holds a finished route's crossed link up, the builder wears
            // away and releases it; when the blocker then times out as the last claimant it must not leave the link
            // unclaimed — it stays on as the decay owner until the link wears back to what was there before.
            var holder = Route(11, t[0], t[1], t[2]);
            Roads.StepOneRoute(c, holder);
            Check(holder.state == RouteState.Blocked && holder.changed == 0 && st.Edge(shared).claims.Contains(11), "holder did not block on the shared link");
            Roads.Degrade(c, st, Tuning.T);
            Check(st.Route(1) == null && !st.Edge(shared).claims.Contains(1), "A did not release the link held up by the blocker");
            holder.blockedSince = SimClock.Now - Tuning.T.roadBlockedDaysToAbandon * GenDate.TicksPerDay;
            Roads.StepOneRoute(c, holder);
            Check(st.Route(11) != null && st.Edge(shared) != null && st.Edge(shared).claims.Contains(11), "timed-out last claimant left its link unclaimed");
            int wore = 0;
            while (st.Edge(shared) != null && wore++ < 40) Roads.Degrade(c, st, Tuning.T);
            Check(Roads.RoadBetween(t[0], t[1]) == null && st.Route(11) == null, "the link never returned to its baseline");
            Check(Roads.LaySegment(t[0], t[1], dirt) == LayResult.Changed, "shared link could not be restored for the next case");

            // A caravan finishes the missing piece while the blocked route alone claims the first link.
            // Free completion must leave someone to wear that first link back to its original grade.
            var crosser = Route(12, t[0], t[1], t[2]);
            Roads.StepOneRoute(c, crosser);
            Check(crosser.state == RouteState.Blocked && crosser.changed == 0 &&
                st.Edge(shared).claims.Count == 1 && st.Edge(shared).claims.Contains(crosser.id), "missing sole claim before free completion");
            Check(Roads.LaySegment(t[1], t[2], dirt, player: true) == LayResult.Changed, "caravan could not lay the last link");
            Roads.StepOneRoute(c, crosser);
            Check(crosser.changed == 0 && !crosser.Building, "the route did not finish for free");
            wore = 0;
            while (st.Edge(shared) != null && wore++ < 40) Roads.Degrade(c, st, Tuning.T);
            Check(Roads.RoadBetween(t[0], t[1]) == null, "free completion orphaned the crossed link");
            Check(Roads.RoadBetween(t[1], t[2]) == dirt, "the player's own link was degraded");
            Check(st.Route(crosser.id) == null, "the free-completed route was never forgotten");
            Roads.RestoreLink(t[0], t[1], null);
            Roads.RestoreLink(t[1], t[2], null);
            Check(Roads.LaySegment(t[0], t[1], dirt) == LayResult.Changed, "shared link could not be restored after free completion");

            var b = Route(3, t[0], t[1], t[2]);
            fs.treasury = 10000f;
            if (scenario == "live" || scenario == "Finished") Roads.StepOneRoute(c, b);
            if (scenario != "live")
            {
                // Older saves recorded the traversal, but only kept claims for the paid segments.
                b.claimed.Remove(shared);
                st.Edge(shared).claims.Remove(b.id);
                if (b.state == RouteState.Finished) b.next = 0; // A retained finished route covers the full path.
                if (b.Building)
                {
                    b.next = 1;
                    b.state = Enum.Parse<RouteState>(scenario);
                    if (b.state == RouteState.Blocked) b.blockedSince = SimClock.Now;
                }
                st = c.roadState = Reload(st, legacy: true);
                loads++;
                b = st.Route(3);
            }
            Check(b.claimed.Contains(shared) && st.Edge(shared).claims.Contains(b.id), "traversed link has no reciprocal claim");
            if (b.Building)
            {
                fs.treasury = Tuning.T.roadTreasuryReserve;
                Roads.StepOneRoute(c, b);
                Check(b.state == RouteState.Blocked && b.changed == 0 && b.paid == 0 && b.next == 1, "did not block at the unpaid link");
                fs.treasury = 10000f;
            }
            Roads.Degrade(c, st, Tuning.T);
            Check(Roads.RoadBetween(t[0], t[1]) == dirt && st.Route(1) == null, "A's decay lowered B's road");
            if (b.Building) Roads.StepOneRoute(c, b);
            float cost = Roads.NpcCost(dirt, t[1], t[2]);
            Check(b.state == RouteState.Finished && b.changed == 1 && b.paid == cost && fs.treasury == 10000f - cost, "wrong grade, cost or change count");

            // The untraversed suffix, abandoned routes, insufficient grades, player links and external edits stay unclaimed.
            Route(4, t[1], t[2]);
            var abandoned = Route(5, t[1], t[2]);
            abandoned.next = 1;
            abandoned.state = RouteState.Abandoned;
            var higher = Route(6, t[1], t[2]);
            higher.next = 1;
            higher.def = stone.defName;
            Check(Roads.LaySegment(t[2], t[3], dirt, player: true) == LayResult.Changed, "player did not write dirt");
            Check(Roads.LaySegment(t[3], t[4], dirt) == LayResult.Changed, "external edit lacks original dirt");
            var surface = Roads.Surface();
            Find.WorldGrid.OverlayRoad(new PlanetTile(t[3], surface), new PlanetTile(t[4], surface), stone);
            Route(7, t[2], t[3], t[4], t[5], -1).next = 4;
            void Exclusions(string phase)
            {
                var player = st.Edge(Roads.EdgeKey(t[2], t[3]));
                var edited = st.Edge(Roads.EdgeKey(t[3], t[4]));
                Check(player?.player == true && player.WrittenDef == dirt && player.claims.Count == 0
                    && Raw(surface, t[2], t[3]) == dirt && Raw(surface, t[3], t[2]) == dirt, phase + " player link or claims changed");
                Check(edited?.player == false && edited.WrittenDef == dirt && edited.claims.Count == 0
                    && Raw(surface, t[3], t[4]) == stone && Raw(surface, t[4], t[3]) == stone, phase + " external mismatch or claims changed");
                Check(st.Route(7).claimed.Count == 0, phase + " excluded link claimed by route");
            }
            Exclusions("setup");
            for (int i = 0; i < 2; i++)
            {
                st = c.roadState = Reload(st, legacy: i == 0);
                loads++;
                b = st.Route(3);
                Exclusions($"load {i + 1}");
                Check(b.claimed.Count == 2 && b.claimed.Contains(shared) && b.claimed.Contains(paid)
                    && st.Edge(shared).claims.SequenceEqual(new[] { 3 }) && st.Edge(paid).claims.SequenceEqual(new[] { 3 }), "ownership changed on reload");
                Check(st.routes.Where(r => r.id != 3).All(r => r.claimed.Count == 0)
                    && Roads.RoadBetween(t[3], t[4]) == stone && Roads.RoadBetween(t[4], t[5]) == null, "invalid claim or road edit");
            }
            if (scenario == "live")
            {
                // A finished dirt route crossed vanilla dirt, then somebody else upgraded it.
                var later = Route(9, t[4], t[5]);
                later.def = stone.defName;
                later.state = RouteState.Finished;
                later.changed = later.next = 1;
                Roads.RestoreLink(t[4], t[5], dirt);
                b.tiles.AddRange(new[] { t[3], t[4], t[5] });
                b.next = 5;
                Check(Roads.LaySegment(t[4], t[5], stone, later.id) == LayResult.Changed, "late upgrade failed");
                long upgraded = Roads.EdgeKey(t[4], t[5]);
                // A due route releases a shared link but still owns its other paid segment.
                var keeper = Route(10, t[0], t[1]);
                keeper.next = 1;
                keeper.state = RouteState.Finished;
                keeper.claimed.Add(shared);
                st.Edge(shared).claims.Add(keeper.id);
                b.decaying = true;
                Roads.DecayDue(st, new List<RoadRoute> { b });
                Check(b.claimed.SequenceEqual(new[] { paid }) && st.Edge(upgraded).BaselineDef == dirt, "late upgrade or release precondition");
                st = c.roadState = Reload(st);
                loads++;
                b = st.Route(3);
                Check(b.claimed.SequenceEqual(new[] { paid }) && st.Edge(shared).claims.SequenceEqual(new[] { 10 })
                    && st.Edge(upgraded).claims.SequenceEqual(new[] { 9 }), "current save reclaimed released or later-upgraded link");
                st.Drop(st.Route(9));
                st.Drop(st.Route(10));
            }
            st.Drop(b);
            Check(b.claimed.Count == 0 && st.edges.All(e => e.claims.Count == 0), "dropping B left a claim");
        }
    }
}
