using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace LivingWorld.Testing;

[HarmonyPatch(typeof(WorldChecks), nameof(WorldChecks.Register))]
internal static class AuditMChecks
{
    private static void Postfix()
    {
        if (AutoTest.Plan is not ("normal" or "auditfix")) return;
        Log.Message("[LivingWorld:test] audit M4 registered");
        if (AutoTest.Plan == "auditfix")
        {
            AutoTest.BeforeSave.Add(() =>
            {
                var towns = LivingWorldComponent.Instance.activeSettlements;
                var from = towns.First(x => x.Active && x.Settlement.Faction.HostileTo(Faction.OfPlayer)).Settlement;
                var to = towns.First(x => x.Active && !x.Settlement.Faction.HostileTo(Faction.OfPlayer)
                    && x.Settlement.Faction.HostileTo(from.Faction)).Settlement;
                var band = WorldParty.Launch(LWPartyDefOf.LW_WarBand, from.Faction, from, to);
                band.DiscloseMarch(to);
                if (!band.PublicGoal) errors.Add("M4 missing pre-save announcement");
                CheckMovement(band, to.Tile);
                announced = band.ID;
            });
            AutoTest.AfterReload.Add(() =>
            {
                var band = WorldParty.All.Single(p => p.ID == announced);
                if (band.PublicGoal || band.GetInspectString().Contains(band.Destination.Label))
                    errors.Add("M4 announcement persisted through reload");
                CheckMovement(band, PlanetTile.Invalid);
                band.Disband();
            });
        }
        AutoTest.AfterReload.Add(Check);
        AutoTest.Checks.Add(() => errors);
    }
    private static void CheckMovement(WorldParty band, PlanetTile expected)
    {
        var snapshot = new MovementOverlay();
        snapshot.Collect(band.Tile.Layer, false, true);
        int row = snapshot.IndexOf(band, false);
        if (row < 0 || snapshot.Entries[row].Destination != expected || snapshot.ShowDebug)
            errors.Add("M4 Movement announcement mismatch across reload");
    }

    private static int announced;
    private static readonly List<string> errors = new();

    internal static void Measure(CompSettlementLife origin, CommodityDef good)
    {
        var times = new long[1000];
        for (int i = 0; i < 100; i++) TradePlanner.BetterMarket(origin, good, out _);
        int hits = 0;
        var begin = System.Diagnostics.Stopwatch.GetTimestamp();
        long bytes = System.GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < times.Length; i++)
        {
            var start = System.Diagnostics.Stopwatch.GetTimestamp();
            if (TradePlanner.BetterMarket(origin, good, out _)) hits++;
            times[i] = System.Diagnostics.Stopwatch.GetTimestamp() - start;
        }
        bytes = System.GC.GetAllocatedBytesForCurrentThread() - bytes;
        double ms = 1000d / System.Diagnostics.Stopwatch.Frequency;
        double elapsed = (System.Diagnostics.Stopwatch.GetTimestamp() - begin) * ms;
        System.Array.Sort(times);
        Log.Message($"[LivingWorld:test] M1 calls=1000 hits={hits} rows={TradePlanner.Sell.Count} bytes={bytes} elapsed={elapsed} median={times[499]*ms} p95={times[949]*ms} max={times[999]*ms} ms");
        if (hits != 1000 || times[949] * ms > 0.5 || TradePlanner.Sell.Count > 15) errors.Add("M1 shortlist or timing budget");
    }

    private static void Check()
    {
        var c = LivingWorldComponent.Instance;
        var origin = c.activeSettlements.First(x => x.Active).Settlement;
        var dest = c.activeSettlements.First(x => x.Active && x.Settlement.Faction != origin.Faction).Settlement;
        WorldParty p = WorldParty.Launch(LWPartyDefOf.LW_Envoy, origin.Faction, origin, dest);
        try
        {
            p.silver = 789;
            p.targetFactionId = dest.Faction.loadID;
            string info = p.GetInspectString();
            if (info.Contains(dest.Label) || info.Contains("789") || info.Contains(origin.Label) || p.Label.Contains(origin.Label))
                errors.Add("M4 private mission or purse exposed");
        }
        finally { p.Disband(); }
        if (AutoTest.Plan == "auditfix")
        {
            March(c);
            if (ModsConfig.OdysseyActive) CheckDistances();
            else Log.Message("[LivingWorld:test] M3 SKIP Odyssey unavailable");
            if (ModsConfig.RoyaltyActive)
            {
                try { Log.Message($"[LivingWorld:test] M1 titled sale {AgencyChecks.AuditMarketTip().Replace('\n', ' ')}"); }
                catch (System.InvalidOperationException ex) { errors.Add("M1 " + ex.Message); }
            }
            else Log.Message("[LivingWorld:test] M1 title SKIP Royalty unavailable");
        }
    }

    internal static Map OrbitalHome()
    {
        var orbital = new Map();
        orbital.info.parent = (Settlement)WorldObjectMaker.MakeWorldObject(WorldObjectDefOf.Settlement);
        orbital.Parent.SetFaction(Faction.OfPlayer);
        orbital.Parent.Tile = new PlanetTile(0, Find.WorldGrid.Orbit);
        return orbital;
    }

    internal static void CheckDistances(Map orbital = null, System.Action<Map> draw = null)
    {
        var maps = Find.Maps;
        var original = maps.ToArray();
        var home = Neighbourhood.Home;
        orbital ??= OrbitalHome();
        var town = LivingWorldComponent.Instance.activeSettlements.First(x => x.Active).Settlement;
        try
        {
            maps.Clear();
            maps.Add(orbital);
            if (!orbital.IsPlayerHome || orbital.Tile.Layer.IsRootSurface || Neighbourhood.Home != null
                || Page_Settlements.DistanceText(Neighbourhood.Home, town) != "—")
                throw new System.InvalidOperationException("M3 orbital-only distance");
            draw?.Invoke(null);
            maps.Add(home);
            if (Neighbourhood.Home != home || Page_Settlements.DistanceText(Neighbourhood.Home, town)
                != Find.WorldGrid.ApproxDistanceInTiles(home.Tile, town.Tile).ToString("F0"))
                throw new System.InvalidOperationException("M3 mixed-home distance");
            draw?.Invoke(home);
            if (draw == null) Log.Message("[LivingWorld:test] M3 orbital-only dash and mixed-home surface distance");
        }
        finally
        {
            maps.Clear();
            maps.AddRange(original);
        }
    }

    private static void March(LivingWorldComponent c)
    {
        var from = c.activeSettlements.First(x => x.Active && x.Settlement.Faction.HostileTo(Faction.OfPlayer)).Settlement;
        var to = c.activeSettlements.First(x => x.Active && !x.Settlement.Faction.HostileTo(Faction.OfPlayer)
            && x.Settlement.Faction.HostileTo(from.Faction));
        var town = to.Settlement;
        var band = WorldParty.Launch(LWPartyDefOf.LW_WarBand, from.Faction, from, town);
        var follow = new FollowKey { kind = FollowKind.Town, id = town.ID, label = town.Label };
        var settings = Find.PlaySettings;
        var old = (settings.showBasesExpandingIcons, settings.showImportantExpandingIcons, LivingWorldMod.Stored.sieges, Tuning.T.siegeAlertMaxPerDay);
        var page = new Page_Region();
        int now = Find.TickManager.TicksGame;
        bool Visible()
        {
            page.RefreshMatters(now, 0, false, 1);
            return page.matters.Any(m => m.kind == MatterKind.Siege && m.sortId == band.ID);
        }
        var restore = NoticesChecks.SnapshotTributePresentation();
        try
        {
            settings.showBasesExpandingIcons = settings.showImportantExpandingIcons = LivingWorldMod.Stored.sieges = true;
            c.followed.Add(follow);
            if (!Sieges.Relevant(town, band) || Visible()) errors.Add("M4 late follow revealed destination");
            var hire = new HireContract { id = c.NextId(), bandId = band.ID, sourceId = from.ID, hirerId = from.Faction.loadID,
                targetId = town.ID, enemyId = town.Faction.loadID, phase = HirePhase.Marching };
            c.hires.Add(hire);
            band.recordId = hire.id;
            try
            {
                bool Order()
                {
                    page.RefreshMatters(now, 0, false, 1);
                    return page.matters.Any(m => m.kind == MatterKind.Hire && m.sortId == hire.id);
                }
                if (!band.PublicGoal || !Order()) errors.Add("M4 valid order hidden");
                hire.enemyId = from.Faction.loadID;
                if (band.PublicGoal || Order()) errors.Add("M4 stale hire disclosed");
            }
            finally { c.hires.Remove(hire); band.recordId = -1; }
            int count = Sieges.StatAlertsSuppressed;
            Tuning.T.siegeAlertMaxPerDay = 0;
            Sieges.Notify_Marching(band, to);
            if (Sieges.StatAlertsSuppressed != count + 1 || Visible() || band.PublicGoal) errors.Add("M4 suppressed march disclosed");
            Tuning.T.siegeAlertMaxPerDay = 100;
            Sieges.Notify_Marching(band, to);
            if (!band.PublicGoal || !Visible()) errors.Add("M4 actual announcement not visible");
            var layer = Find.WorldSelector.SelectedLayer;
            if (ModsConfig.OdysseyActive)
            {
                try
                {
                    Find.WorldSelector.SelectedLayer = Find.WorldGrid.Orbit;
                    if (Visible() || band.PublicGoal) errors.Add("M4 different layer retained");
                }
                finally { Find.WorldSelector.SelectedLayer = layer; }
            }
            settings.showBasesExpandingIcons = false;
            if (Visible() || band.PublicGoal) errors.Add("M4 hidden town retained");
            settings.showBasesExpandingIcons = true;
            if (!Visible()) errors.Add("M4 restored town missing");
            settings.showImportantExpandingIcons = false;
            if (Visible() || band.PublicGoal) errors.Add("M4 hidden band retained");
        }
        finally
        {
            (settings.showBasesExpandingIcons, settings.showImportantExpandingIcons, LivingWorldMod.Stored.sieges, Tuning.T.siegeAlertMaxPerDay) = old;
            c.followed.Remove(follow);
            band.Disband();
            restore();
        }
    }
}
