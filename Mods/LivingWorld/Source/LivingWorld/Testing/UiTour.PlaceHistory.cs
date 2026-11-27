using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace LivingWorld.Testing
{
    public static partial class UiTour
    {
        static partial void RegisterPlaceHistoryTour()
        {
            const string rebuildStep = "place-resettled";
            Settlement origin = null, old = null, rebuilt = null;
            DestroyedSettlement ruin = null;
            ChronicleEntry razed = null;
            PlanetTile site = PlanetTile.Invalid;

            AddTraceStep("place-ruin", () =>
            {
                CleanUpInvite();
                LivingWorldComponent comp = TraceContext.Live;
                Map home = Neighbourhood.Home;
                if (comp == null || home == null) throw new InvalidOperationException("Places tour SKIP: no live colony");
                Faction attacker = null;
                var nearby = new List<PlanetTile>();
                foreach (Settlement town in comp.activeSettlements.Where(t => t.Active).Select(t => t.Settlement)
                    .OrderBy(t => Find.WorldGrid.ApproxDistanceInTiles(home.Tile, t.Tile)))
                {
                    if (SettlementOps.SettlementCount(town.Faction) < 2) continue;
                    Territory.PassableWithin(town.Tile, 12, nearby);
                    site = nearby.Where(tile => !Find.WorldObjects.AnyWorldObjectAt(tile)
                            && NewsChecks.CanRebuildSite(tile, null, town.Faction) && TileFinder.IsValidTileForNewSettlement(tile))
                        .DefaultIfEmpty(PlanetTile.Invalid).First();
                    if (!site.Valid) continue;
                    attacker = comp.factionStates.Select(state => state.faction).FirstOrDefault(f => f != null && f != town.Faction && !f.defeated);
                    if (attacker == null) continue;
                    origin = town;
                    break;
                }
                if (origin == null) throw new InvalidOperationException("Places tour SKIP: no clear site with a viable founder and attacker");

                ChronicleLog log = comp.chronicle;
                ChronicleLog.State history = log.Snapshot();
                TimeSpeed speed = Find.TickManager.CurTimeSpeed;
                FactionState founder = comp.StateFor(origin.Faction);
                int goalProgress = founder.goalProgress;
                int settled = Expansion.StatSettled;
                HoldTraceFixture(() =>
                {
                    Find.World.UI.inspectPane.OpenTabType = null;
                    Find.WorldSelector.ClearSelection();
                    foreach (WorldObject obj in new WorldObject[] { old, ruin, rebuilt })
                        if (obj?.Spawned == true) obj.Destroy();
                    log.Restore(history);
                    founder.goalProgress = goalProgress;
                    Expansion.StatSettled = settled;
                    Find.TickManager.CurTimeSpeed = speed;
                }, throughStep: rebuildStep);

                Find.TickManager.CurTimeSpeed = TimeSpeed.Paused;
                Rand.PushState(0x504C4143);
                try
                {
                    old = SettlementOps.Found(origin.Faction, site, 100f);
                    if (!old.Spawned || SettlementOps.CapitalOf(origin.Faction) == old)
                        throw new InvalidOperationException("Places tour SKIP: the disposable settlement is absent or a capital");
                    // Match the battle record while keeping the tour's disposable raze out of military and refugee bookkeeping.
                    ChronicleEventDef def = LWChronicleDefOf.LW_SettlementRazed;
                    string text = def.text.Formatted(attacker.Name.Named("ATTACKER"), old.Label.Named("SETTLEMENT"),
                        old.Faction.Name.Named("DEFENDER")).Resolve();
                    razed = log.Record(def, text, attacker, old.Faction, old, silent: true);
                    SettlementOps.Raze(old, attacker);
                }
                finally { Rand.PopState(); }
                ruin = Find.WorldObjects.DestroyedSettlementAt(site);
                if (!old.Destroyed || ruin?.Spawned != true || ruin.Tile != site)
                    throw new InvalidOperationException("Places tour: the raze did not produce a ruin on the controlled tile");
                OpenPlaceHistory(ruin, razed);
            });

            AddTraceStep(rebuildStep, () =>
            {
                LivingWorldComponent comp = TraceContext.Live;
                if (comp == null || ruin?.Spawned != true || Find.WorldObjects.DestroyedSettlementAt(site) != ruin
                    || !NewsChecks.CanRebuildSite(site, ruin, origin.Faction))
                    throw new InvalidOperationException("Places tour SKIP: the actual ruin is no longer clear for resettlement");
                Rand.PushState(0x52454244);
                try { rebuilt = Expansion.Settle(comp, origin.Faction, origin, site, 100f); }
                finally { Rand.PopState(); }
                if (!ruin.Destroyed || rebuilt?.Spawned != true || rebuilt.Tile != site || rebuilt.ID == old.ID)
                    throw new InvalidOperationException("Places tour: resettlement did not replace the ruin on the controlled tile");
                ChronicleEntry record = comp.chronicle.entries.LastOrDefault(e => e.defName == "LW_RuinResettled"
                    && e.worldObjectId == rebuilt.ID && Territory.LayerOf(e.tile) != null && e.tile == site);
                if (record == null || !record.text.Contains(rebuilt.Label) || !razed.text.Contains(old.Label))
                    throw new InvalidOperationException("Places tour: the records are missing the rebuilt or razed town's name");
                OpenPlaceHistory(rebuilt, razed, record);
            });
        }

        private static void OpenPlaceHistory(WorldObject obj, params ChronicleEntry[] events)
        {
            Find.MainTabsRoot.EscapeCurrentTab(playSound: false);
            Find.Selector.ClearSelection();
            Find.WorldSelector.ClearSelection();
            CameraJumper.TryJumpAndSelect(obj);
            nextFrame = () =>
            {
                WorldInspectPane pane = Find.World.UI.inspectPane;
                WITab_LocalTraces tab = pane.CurTabs?.OfType<WITab_LocalTraces>().SingleOrDefault();
                if (tab == null || !tab.IsVisible || Find.WorldSelector.SingleSelectedObject != obj)
                    throw new InvalidOperationException("Places tour: the selected object has no Local records tab");
                string[] expected = events.Select(NewsChecks.PlaceRow).Prepend("LW_PlacesRecorded".Translate().Resolve()).ToArray();
                ExpectTraceRepaint(tab, rows => Find.WorldSelector.SingleSelectedObject == obj
                    && rows.Take(expected.Length).SequenceEqual(expected));
                pane.OpenTabType = typeof(WITab_LocalTraces);
            };
        }
    }
}
