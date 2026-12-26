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
    // The altitude ladder is bounded below by the expansion zoom: under ~150 the world camera leaves it,
    // the icons stop drawing and the step could never pass, so 152 is the floor.
    private static List<Settlement> splitCandidates = new List<Settlement>();
    private static readonly float[] SplitAltitudes = { 195f, 178f, 162f, 152f };
    private static int splitCandidate, splitAltitude;
    private static bool splitSearchDone;
    private static float splitBestGap = float.MaxValue;
    // Repaints and time a pair has been out of sight or not standing still, for the search and its log line.
    private static int splitUnseen, splitUnsettled;
    private static float splitUnseenSince;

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
        var importantIcons = Find.PlaySettings.showImportantExpandingIcons;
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
            Find.PlaySettings.showImportantExpandingIcons = importantIcons;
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
        splitUnseen = splitUnsettled = 0;
        if (splitParent.ExpandingIconColor == splitChild.ExpandingIconColor) throw new InvalidOperationException("same icon tint");
        if (world)
        {
            splitPanel = splitChild;
            Find.PlaySettings.showBasesExpandingIcons = true;
            Find.PlaySettings.showImportantExpandingIcons = true;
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
        string Hidden(Settlement town, out Rect box)
        {
            box = ExpandableWorldObjectsUtility.ExpandedIconScreenRect(town);
            if (!ExpandableWorldObjectsUtility.IsExpanded(town)) return $"{town.Label} has no expanded icon (altitude {Find.WorldCameraDriver.altitude:F0}, zoom {Find.WorldCameraDriver.CurrentZoom})";
            if (town.HiddenBehindTerrainNow()) return $"{town.Label} is behind the planet";
            return box.xMin > 0 && box.yMin > 0 && box.xMax < UI.screenWidth && box.yMax < UI.screenHeight - 60 ? null : $"{town.Label} is off the screen at {box}";
        }
        string force = Environment.GetEnvironmentVariable("LIVINGWORLD_TOUR_FORCE_ICON_OVERLAP");
        string hidden = Hidden(splitParent, out var a);
        string childHidden = Hidden(splitChild, out var b);
        hidden ??= childHidden;
        if (hidden != null)
        {
            lastIcons = default;
            if (splitUnseen++ == 0) splitUnseenSince = Time.realtimeSinceStartup;
            // The icons fade in after a jump; a pair still out of sight after that never comes by waiting.
            if (splitUnseen >= 30 && Time.realtimeSinceStartup - splitUnseenSince > 4f) SplitIconsSearchAdvance(hidden);
            return;
        }
        splitUnseen = 0;
        // Negative gap = the two icon boxes overlap on both axes, exactly what Rect.Overlaps reports.
        float gap = Mathf.Max(a.xMin - b.xMax, b.xMin - a.xMax, a.yMin - b.yMax, b.yMin - a.yMax);
        splitBestGap = Mathf.Min(splitBestGap, gap);
        // Test-only knobs: =2 counts every pair as overlapping (proves the bound fails loudly); =1 counts only the
        // first configuration (the search climbs out of one overlap), so the forced overlap needs no world surgery.
        if (gap < 0 || force == "2" || (force == "1" && splitCandidate == 0 && splitAltitude == 0))
        {
            SplitIconsSearchAdvance(gap < 0 ? $"icons overlap by {-gap:F0}px" : "forced overlap (test knob)");
            return;
        }
        // The camera re-derives its rotation every frame, so a still picture moves by fractions of a pixel: never compare exactly.
        bool Still(Rect was, Rect now) => was.width > 0f && (was.center - now.center).sqrMagnitude < 1f;
        if (!Still(lastIcons.parent, a) || !Still(lastIcons.child, b)) splitUnsettled++;
        else
        {
            splitSearchDone = true;
            Log.Message($"[LivingWorld:splits] icons apart by {gap:F0}px, moved {(lastIcons.parent.center - a.center).magnitude:G3}px in the last frame, unsettled frames {splitUnsettled}, parent {splitParent.Label}, altitude {SplitAltitudes[splitAltitude]:F0}");
            TraceRepaint(splitPanel, new[] { splitParent.Label, splitChild.Label });
        }
        lastIcons = (a, b);
    }

    /// <summary>The overlap search: try every candidate parent town at the current altitude, then lower the altitude one step; past the
    /// bound the step fails loudly.</summary>
    private static void SplitIconsSearchAdvance(string why)
    {
        Log.Message($"[LivingWorld:splits] icon search: {why} (parent {splitParent.Label}, best gap so far {(splitBestGap == float.MaxValue ? float.NaN : splitBestGap):F0}px)");
        if (splitCandidate < splitCandidates.Count - 1) splitCandidate++;
        else if (splitAltitude < SplitAltitudes.Length - 1) { splitAltitude++; splitCandidate = 0; }
        else
        {
            // No configuration separates the pair at any legal altitude: the step fails loudly through the outer repaint
            // timeout, which names this pending reason instead of masking it with a generic repaint complaint.
            splitSearchDone = true;
            DeclareTourStepGrace(RepaintTimeout,
                $"split-world-icons: no separated parent/child icons (parents {string.Join(", ", splitCandidates.Select(t => t.Label))}; altitudes {string.Join("/", SplitAltitudes.Select(a => a.ToString("F0")))}; best gap {(splitBestGap == float.MaxValue ? float.NaN : splitBestGap):F0}px; last {why})");
            nextAt = Time.realtimeSinceStartup; // the outer repaint timeout names the pending reason on the next tick
            return;
        }
        splitUnseen = splitUnsettled = 0;
        nextAt = Time.realtimeSinceStartup + RepaintTimeout; // each pair gets its time: the search is finite
        splitParent = splitCandidates[splitCandidate];
        var camera = Find.WorldCameraDriver;
        var desired = Traverse.Create(camera).Field("desiredAltitude");
        camera.JumpTo((splitParent.DrawPos + splitChild.DrawPos) * .5f);
        camera.altitude = SplitAltitudes[splitAltitude];
        desired.SetValue(SplitAltitudes[splitAltitude]);
        lastIcons = default;
    }


}
