using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace LivingWorld.Testing;

public static partial class UiTour
{
    private static void RegisterFactionSplitsTour()
    {
        AddTraceStep("split-factions", () => ShowSplit(false));
        AddTraceStep("split-world-icons", () => ShowSplit(true));
    }

    private static Settlement splitParent, splitChild;
    private static (Rect parent, Rect child) lastIcons;
    private static object splitPanel;
    private static bool rngChanged;
    // The icon-overlap search: candidate parent towns (best first), the altitude ladder and what it measured so far.
    // The ladder is bounded below by the expansion zoom: under ~150 the world camera leaves it, the icons stop
    // drawing and the step could never pass, so 152 is the floor.
    private static List<Settlement> splitCandidates = new List<Settlement>();
    private static readonly float[] SplitAltitudes = { 195f, 178f, 162f, 152f };
    private static int splitCandidate, splitAltitude;
    private static bool splitSearchDone;
    private static float splitBestGap = float.MaxValue;

    private static object SplitRng() => AccessTools.Method(typeof(SplitChecks), "RandomState").Invoke(null, null);
    private static void BeforeSplitRows(out object __state) => __state = ExpectsTraceRepaint(splitPanel) ? SplitRng() : null;
    private static void AfterSplitRows(object __state)
    {
        if (__state != null && !__state.Equals(SplitRng())) rngChanged = true;
    }

    private static void ShowSplit(bool world)
    {
        if (!AutoTest.BridgeFiredForTour && Find.TickManager.TicksGame - AutoTest.StartTick < 3 * GenDate.TicksPerHour)
        {
            nextFrame = () => ShowSplit(world);
            return;
        }
        var comp = LivingWorldComponent.Instance;
        var speed = Find.TickManager.CurTimeSpeed;
        var icons = Find.PlaySettings.showBasesExpandingIcons;
        var camera = Find.WorldCameraDriver;
        var rotation = camera.sphereRotation;
        var height = camera.altitude;
        var desired = Traverse.Create(camera).Field("desiredAltitude");
        float zoom = desired.GetValue<float>();
        var restoreSelection = RoadChecks.PreserveRoadSelection(comp.world.UI);
        var before = Find.FactionManager.AllFactions.ToHashSet();
        var wars = comp.wars;
        var news = comp.chronicle;
        var legends = comp.legends;
        int rebellions = comp.rebellions;
        var tab = DefDatabase<MainButtonDef>.GetNamed("LW_Chronicle");
        var window = (MainTabWindow_Chronicle)tab.TabWindow;
        var page = Traverse.Create(window).Field("pages").GetValue<List<ChroniclePage>>().OfType<Page_Factions>().Single();
        int oldFocus = page.focusedFaction, pending = Page_Factions.pendingFocus;
        var scroll = Traverse.Create(page).Field("scroll");
        var previous = scroll.GetValue<Vector2>();
        var patch = new Harmony("LivingWorld.Testing.SplitTour");
        var target = world ? AccessTools.Method(typeof(ExpandableWorldObjectsUtility), "ExpandableWorldObjectsOnGUI")
                           : AccessTools.Method(typeof(Page_Factions), "Draw");
        HoldTraceFixture(() =>
        {
            patch.Unpatch(target, HarmonyPatchType.All, patch.Id);
            Find.MainTabsRoot.EscapeCurrentTab(playSound: false);
            scroll.SetValue(previous);
            page.focusedFaction = oldFocus;
            Page_Factions.pendingFocus = pending;
            Find.PlaySettings.showBasesExpandingIcons = icons;
            camera.sphereRotation = rotation;
            camera.altitude = height;
            desired.SetValue(zoom);
            restoreSelection();
            if (world) CameraJumper.TryHideWorld();
            foreach (var f in Find.FactionManager.AllFactions.Where(f => !before.Contains(f)).ToList())
            {
                foreach (var town in Find.WorldObjects.Settlements.Where(t => t.Faction == f).ToList()) town.Destroy();
                comp.factionStates.RemoveAll(fs => fs.faction == f);
                f.temporary = true;
                Traverse.Create(Find.FactionManager).Method("Remove", f).GetValue();
            }
            comp.wars = wars;
            comp.chronicle = news;
            comp.legends = legends;
            comp.rebellions = rebellions;
            comp.RebuildIndexes(false);
            Territory.Rebuild(comp);
            splitPanel = splitParent = splitChild = null;
            splitCandidates.Clear();
            Find.TickManager.CurTimeSpeed = speed;
            if (rngChanged) throw new InvalidOperationException("Factions repaint changed Rand");
        });
        Find.TickManager.CurTimeSpeed = TimeSpeed.Paused;
        comp.wars = new(wars);
        comp.chronicle = new ChronicleLog();
        comp.legends = new(legends);
        rngChanged = false;
        lastIcons = default;
        FactionState parent, child;
        Rand.PushState(72341);
        try
        {
            using var history = SimClock.History(-1);
            // Use the same forced birth and precondition checks as the save fixture.
            (parent, child) = SplitChecks.TourBirth();
        }
        finally { Rand.PopState(); }
        splitChild = child.settlements.Single().Settlement;
        splitCandidates = parent.settlements.Select(x => x.Settlement)
            .OrderBy(t => Math.Abs(Find.WorldGrid.ApproxDistanceInTiles(t.Tile, splitChild.Tile) - 9)).ToList();
        splitParent = splitCandidates.First();
        splitCandidate = splitAltitude = 0;
        splitSearchDone = false;
        splitBestGap = float.MaxValue;
        if (splitParent.ExpandingIconColor == splitChild.ExpandingIconColor) throw new InvalidOperationException("same icon tint");
        if (world)
        {
            splitPanel = splitChild;
            Find.PlaySettings.showBasesExpandingIcons = true;
            Find.MainTabsRoot.EscapeCurrentTab(playSound: false);
            CameraJumper.TryShowWorld();
            Find.WorldSelector.ClearSelection();
            Find.WorldSelector.SelectedLayer = Find.WorldGrid.Surface;
            camera.JumpTo((splitParent.DrawPos + splitChild.DrawPos) * .5f);
            camera.altitude = 195f;
            desired.SetValue(195f);
            patch.Patch(target, postfix: new HarmonyMethod(typeof(UiTour), nameof(SplitIconsPainted)));
            ExpectTraceRepaint(splitPanel, rows => rows.SequenceEqual(new[] { splitParent.Label, splitChild.Label }));
            // Loading the planet and settling the camera can take longer than a single panel repaint.
            nextAt = Time.realtimeSinceStartup + 3 * RepaintTimeout;
            return;
        }
        CameraJumper.TryHideWorld();
        float top = comp.activeSettlements.GroupBy(s => s.Settlement.Faction).Max(g => g.Sum(s => s.garrison));
        child.settlements.Single().garrison = 3 * top + 200;
        splitParent.GetComponent<CompSettlementLife>().garrison = top + 100;
        splitPanel = page;
        var mode = AccessTools.Field(typeof(FactionState), "splitDisposition")?.GetValue(child);
        if (mode == null) throw new InvalidOperationException("no split disposition");
        string label = "LW_SplitDisposition_Line".Translate(("LW_SplitDisposition_" + mode).Translate()).Resolve();
        int warmup = 10;
        var samples = new List<double>();
        patch.Patch(target, prefix: new HarmonyMethod(typeof(UiTour), nameof(BeforeSplitRows)), postfix: new HarmonyMethod(typeof(UiTour), nameof(AfterSplitRows)));
        scroll.SetValue(Vector2.zero);
        Find.MainTabsRoot.SetCurrentTab(tab, playSound: false);
        // The parent is immediately below a split card. Exercise the Legends button
        // and its visibility callback before resetting the scroll for the pair shot.
        page.focusedFaction = -1;
        if (!Page_Legends.FollowFactionLink(parent.factionId) || !window.IsShowing(page))
            throw new InvalidOperationException("Legends link did not open Factions");
        bool focused = false;
        ExpectTraceRepaint(page, rows =>
        {
            if (!focused)
            {
                if (!rows.Contains("focus:" + parent.factionId)) return false;
                if (Page_Factions.pendingFocus != -1 || scroll.GetValue<Vector2>().y <= 0)
                    throw new InvalidOperationException("Legends link did not scroll below the split");
                Log.Message("[LivingWorld:splits] focused parent below split " + parent.factionId);
                focused = true;
                page.focusedFaction = -1;
                scroll.SetValue(Vector2.zero);
                return false;
            }
            if (rows.Count != 4 || rows[0] != child.factionId.ToString() || rows[1] != label) return false;
            // Software rendering can take several seconds per frame. Only a matching repaint
            // advances the sample count and starts the timeout for the next one.
            nextAt = Time.realtimeSinceStartup + RepaintTimeout;
            if (warmup == 10)
                Log.Message($"[LivingWorld:splits] visible child={rows[0]} label={label}");
            if (warmup-- > 0) return false;
            samples.Add(long.Parse(rows[2]) * 1000d / System.Diagnostics.Stopwatch.Frequency);
            if (samples.Count < 100) return false;
            var ordered = samples.Order().ToArray();
            Log.Message($"[LivingWorld:splits] repaints={ordered.Length} rows={rows[3]} median={ordered[49]} p95={ordered[94]} max={ordered[99]} raw={string.Join(",", samples)}");
            if (ordered[94] > 1) throw new InvalidOperationException("Split row repaint above 1ms");
            return true;
        });
    }

    private static void SplitIconsPainted()
    {
        if (!ExpectsTraceRepaint(splitPanel) || !DebugViewSettings.drawWorldObjects || splitSearchDone) return;
        bool Visible(Settlement town, out Rect box)
        {
            box = ExpandableWorldObjectsUtility.ExpandedIconScreenRect(town);
            return ExpandableWorldObjectsUtility.IsExpanded(town) && !town.HiddenBehindTerrainNow()
                && box.xMin > 0 && box.yMin > 0 && box.xMax < UI.screenWidth && box.yMax < UI.screenHeight - 60;
        }
        string force = Environment.GetEnvironmentVariable("LIVINGWORLD_TOUR_FORCE_ICON_OVERLAP");
        if (!Visible(splitParent, out var a) || !Visible(splitChild, out var b)) { lastIcons = default; return; }
        // Negative gap = the two icon boxes overlap on both axes, exactly what Rect.Overlaps reports.
        float gap = Mathf.Max(a.xMin - b.xMax, b.xMin - a.xMax, a.yMin - b.yMax, b.yMin - a.yMax);
        splitBestGap = Mathf.Min(splitBestGap, gap);
        // Test-only knobs: =2 counts every pair as overlapping (proves the bound fails loudly); =1 counts only the
        // first configuration (the search must climb out of one overlap), so the forced overlap needs no world surgery.
        if (gap < 0 || force == "2" || (force == "1" && splitCandidate == 0 && splitAltitude == 0))
        {
            SplitIconsSearchAdvance(gap < 0 ? $"icons overlap by {-gap:F0}px" : "forced overlap (test knob)");
            return;
        }
        if (lastIcons.parent == a && lastIcons.child == b)
        {
            splitSearchDone = true;
            TraceRepaint(splitPanel, new[] { splitParent.Label, splitChild.Label });
        }
        lastIcons = (a, b);
    }

    /// <summary>
    /// The overlap search the painted check drives: try every candidate parent town at the current altitude first,
    /// then lower the altitude one step and restart the candidates (the projection separates them as the camera
    /// comes closer). Past the bound the step fails loudly with the reason - never a silent pass.
    /// </summary>
    private static void SplitIconsSearchAdvance(string why)
    {
        Log.Message($"[LivingWorld:splits] icon search: {why} (parent {splitParent.Label}, best gap so far {(splitBestGap == float.MaxValue ? float.NaN : splitBestGap):F0}px)");
        if (splitCandidate < splitCandidates.Count - 1) splitCandidate++;
        else if (splitAltitude < SplitAltitudes.Length - 1) { splitAltitude++; splitCandidate = 0; }
        else
        {
            splitSearchDone = true;
            DeclareTourStepGrace(RepaintTimeout,
                $"split-world-icons: no separated parent/child icons (parents {string.Join(", ", splitCandidates.Select(t => t.Label))}; altitudes {string.Join("/", SplitAltitudes.Select(a => a.ToString("F0")))}; best gap {(splitBestGap == float.MaxValue ? float.NaN : splitBestGap):F0}px; last {why})");
            nextAt = Time.realtimeSinceStartup; // the outer repaint timeout names the pending reason on the next tick
            return;
        }
        splitParent = splitCandidates[splitCandidate];
        var camera = Find.WorldCameraDriver;
        var desired = Traverse.Create(camera).Field("desiredAltitude");
        camera.JumpTo((splitParent.DrawPos + splitChild.DrawPos) * .5f);
        camera.altitude = SplitAltitudes[splitAltitude];
        desired.SetValue(SplitAltitudes[splitAltitude]);
        lastIcons = default;
    }


}
