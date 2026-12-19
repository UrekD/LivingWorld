using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;
using static LivingWorld.Testing.MovementChecks;

namespace LivingWorld.Testing;

public static partial class UiTour
{
    // The icon-zoom steps: at the closest world zoom the expanding icon fades out (ExpandableWorldObjectsUtility.RawTransitionPct -> 0)
    // and WorldObject.Draw draws Material as a tangential quad (WorldRendererUtility.DrawQuadTangentialToPlanet, rotationAngle 0), whose
    // texture "up" is Cross(normal, up) = east-west. The close shot frames a live LW party next to a vanilla settlement/caravan drawn by
    // the same path, so the shot shows whether the party's upright expanding-icon PNG comes out rotated there; the far shot is the
    // unchanged expanding-icon look. Each step is self-contained (a focused run stages its own scene) and puts the camera and any party
    // it launched back.
    private static WorldParty iconZoomParty;
    private static WorldObject iconZoomNeighbour;
    private static float iconZoomTiles;
    private static float iconZoomTileUnits;
    private static bool iconZoomLaunched;
    private static bool iconFixtureHeld;
    private static bool iconPollLogged;
    private static bool iconProbeArmed;

    // View half-spans on the surface at the two zooms (camera 25 / 60 units above the 100-radius planet, 20 deg
    // vertical fov: ~25*tan(10 deg) ~ 4.4 and ~60*tan(10 deg) ~ 10.6 units); the pair must sit inside them (R4).
    private const float IconZoomCloseHalfSpanUnits = 4.4f;
    private const float IconZoomFarHalfSpanUnits = 10.5f;

    // R4/N4: a close-zoom quad is 0.7 * AverageTileSize wide, so the comparison floor is that width plus a margin -
    // the old 0.25-unit floor let overlapping quads pass. Far-zoom icons are screen-sized expanding icons (vanilla
    // draws them at 30 px * expandingIconDrawSize), where world units do not map to pixels: the far shot estimates
    // the on-screen separation in driver space and labels the shot 'party icon only' below two icon widths.
    private const float IconZoomSeparationMarginUnits = 0.05f;
    private const float IconZoomFarMinSeparationPixels = 64f;

    private static float IconZoomSeparationFloor(float tileUnits) => 0.7f * tileUnits + IconZoomSeparationMarginUnits;

    /// <summary>How long the step waits for the zoom, the framing and the probe record before failing loudly
    /// (under the repaint grace of UiTour, which LIVINGWORLD_TOUR_REPAINT_TIMEOUT can raise).</summary>
    private const float IconZoomSettleTimeout = 240f;

    // N10: slack on top of the settle timeout for the pre-scene long-event wait and the harness's own pacing, so
    // the step's Require names the true pending reason before the outer repaint timeout can fire.
    private const float IconZoomPreSceneGraceSeconds = 60f;

    static partial void AddIconZoomSteps(List<(string, Action)> steps);

    static partial void AddIconZoomSteps(List<(string, Action)> steps)
    {
        steps.Add(("iconzoom-close", () => IconZoomStep(close: true)));
        steps.Add(("iconzoom-far", () => IconZoomStep(close: false)));
    }

    private static void IconZoomStep(bool close)
    {
        // N10: the step's settle budget (IconZoomSettleTimeout) outlasts the tour's default repaint grace; declare
        // it and name the phase, so the outer repaint timeout reports the pending reason instead of masking it.
        DeclareTourStepGrace(IconZoomSettleTimeout + IconZoomPreSceneGraceSeconds, "the icon-zoom scene is being staged");
        // No bridge guard: the step stages its own party (LaunchIconZoomParty) when the save has none near a town,
        // and the quad path it shoots does not depend on the bridge. Only pending async events are waited out.
        if (LongEventHandler.AnyEventNowOrWaiting)
        {
            tourPendingReason = "the host's pending long events";
            nextFrame = () => IconZoomStep(close);
            return;
        }
        IconZoomScene(close);
    }

    private static void IconZoomScene(bool close)
    {
        Require(Find.PlaySettings.showImportantExpandingIcons,
            "the important expanding icons setting is off, so RawTransitionPct is pinned at 0 at every zoom");
        if (!(iconZoomParty is { Spawned: true, Destroyed: false } && iconZoomNeighbour is { Spawned: true, Destroyed: false }))
        {
            PickIconZoomPair();
            float halfSpan = close ? IconZoomCloseHalfSpanUnits : IconZoomFarHalfSpanUnits;
            if (iconZoomParty == null || iconZoomTiles * iconZoomTileUnits > halfSpan) LaunchIconZoomParty($"no party within {halfSpan:F0} units of a town at this zoom");
            if (!iconFixtureHeld)
            {
                var camera = Find.WorldCameraDriver;
                var desired = AccessTools.Field(typeof(WorldCameraDriver), "desiredAltitude");
                var pose = (camera.sphereRotation, camera.altitude, desired.GetValue(camera));
                // N9: pause the march through the whole scene - the staged merchant otherwise walks onto the town
                // and the cached tile gap outlives the positions it described. The cleanup puts the speed back.
                TimeSpeed sceneSpeed = Find.TickManager.CurTimeSpeed;
                Find.TickManager.CurTimeSpeed = TimeSpeed.Paused;
                HoldTraceFixture(() =>
                {
                    // N8: disarm BEFORE the destroy - a throwing Destroy must not leave the hooks installed.
                    iconProbeArmed = false;
                    IconZoomQuadProbe.Disarm();
                    // The step may have restaged (R4): destroy whatever party the fixture launched at cleanup time.
                    if (iconZoomLaunched && iconZoomParty is { } launched && !launched.Destroyed) launched.Destroy();
                    iconZoomLaunched = false;
                    camera.sphereRotation = pose.Item1;
                    camera.altitude = pose.Item2;
                    desired.SetValue(camera, pose.Item3);
                    Find.TickManager.CurTimeSpeed = sceneSpeed;
                    iconFixtureHeld = false;
                }, close ? "iconzoom-far" : null);
                iconFixtureHeld = true;
            }
        }
        Find.MainTabsRoot.EscapeCurrentTab(playSound: false);
        Find.WindowStack.TryRemove(typeof(FloatMenu), doCloseSound: false);
        Find.WorldSelector.ClearSelection();
        CameraJumper.TryShowWorld();
        CameraJumper.TryJump(iconZoomParty);
        var driver = Find.WorldCameraDriver;
        var desiredAltitude = AccessTools.Field(typeof(WorldCameraDriver), "desiredAltitude");
        float target = close ? WorldCameraDriver.MinAltitude : 160f;
        float deadline = Time.realtimeSinceStartup + IconZoomSettleTimeout;
        string problem = null;
        int reachedFrames = 0;
        int pollCount = 0;
        System.Action poll = null;
        poll = () =>
        {
            // N9: the scene-start pause can be refused (TickManager.PlayerCanControl is false while the start
            // screen fades) or restored by another system; re-assert it every poll so the staged pair holds
            // still through capture.
            if (Find.TickManager.CurTimeSpeed != TimeSpeed.Paused) Find.TickManager.CurTimeSpeed = TimeSpeed.Paused;
            if (!iconPollLogged)
            {
                iconPollLogged = true;
                Log.Message($"[LivingWorld:ui] iconzoom poll: tick {Find.TickManager.TicksGame} worldRendered {WorldRendererUtility.WorldRendered} altitude {driver.altitude:F1} zoom {(int)driver.CurrentZoom} rawTransitionPct {ExpandableWorldObjectsUtility.RawTransitionPct:F4} target {target}");
            }
            pollCount++;
            if (pollCount % 15 == 0)
                Log.Message($"[LivingWorld:ui] iconzoom poll {pollCount}: tick {Find.TickManager.TicksGame} altitude {driver.altitude:F1} desired {desiredAltitude.GetValue(driver)} zoom {(int)driver.CurrentZoom} rawTransitionPct {ExpandableWorldObjectsUtility.RawTransitionPct:F4} frame {Time.frameCount} speed {Find.TickManager.CurTimeSpeed} pending {LongEventHandler.AnyEventNowOrWaiting} state {Current.ProgramState}");
            Require(Time.realtimeSinceStartup <= deadline, $"icon-zoom did not settle within {IconZoomSettleTimeout:F0}s: {problem ?? "the zoom was never reached"}");
            driver.altitude = target;
            desiredAltitude.SetValue(driver, target);
            driver.ApplyMapPositionToGameObject();
            float pct = ExpandableWorldObjectsUtility.RawTransitionPct;
            bool reached = close ? pct <= 0.0001f && (int)driver.CurrentZoom == 0 : pct >= 0.999f && (int)driver.CurrentZoom > 0;
            if (!reached)
            {
                reachedFrames = 0;
                nextFrame = poll;
                return;
            }
            reachedFrames++;
            if (reachedFrames < 3) // let the camera transform catch up with the forced altitude and the snap jump before judging framing
            {
                nextFrame = poll;
                return;
            }
            // R4/N1: framing gates only the shot - the shot is a comparison when the pair sits inside the view
            // half-span at THIS zoom and the camera is centred on the party; otherwise restage the adjacent pair
            // once, then skip the shot loudly. The close step's angle check runs whatever the framing says: a
            // framing SKIP must never PASS the plan with no angle assertion (N1), and only the shot needs framing.
            string framing = IconZoomFramingProblem(close);
            if (framing != null)
            {
                if (framing.StartsWith("the camera is", StringComparison.Ordinal))
                {
                    CameraJumper.TryJump(iconZoomParty); // something re-aimed the camera: snap it back onto the party
                    nextFrame = poll;
                    return;
                }
                if (!iconZoomLaunched)
                {
                    LaunchIconZoomParty($"the picked neighbour is not frameable here ({framing})");
                    CameraJumper.TryJump(iconZoomParty);
                    nextFrame = poll;
                    return;
                }
                Log.Message($"[LivingWorld:ui] iconzoom {(close ? "close" : "far")}: SKIP shot - {framing}; {(close ? "the angle check below still runs" : "step skipped")}");
                if (!close) return;
            }
            else
            {
                Log.Message($"[LivingWorld:ui] iconzoom {(close ? "close" : "far")}: party '{iconZoomParty.Label}' ({iconZoomParty.kind?.label}) on tile {iconZoomParty.Tile}, " +
                            $"neighbour '{iconZoomNeighbour.Label}' ({iconZoomNeighbour.GetType().Name}) {iconZoomTiles:F2} tiles ({iconZoomTiles * iconZoomTileUnits:F1} units cached, " +
                            $"current separation {IconZoomLiveSeparation():F2} units, average tile {iconZoomTileUnits:F1}); " +
                            $"altitude {driver.altitude:F1} zoom {(int)driver.CurrentZoom} rawTransitionPct {pct:F4} icons on {Find.PlaySettings.showImportantExpandingIcons}; launched {iconZoomLaunched}");
                if (!close)
                {
                    // N4: far-zoom icons are screen-sized expanding icons (vanilla: 30 px * expandingIconDrawSize), so
                    // world units do not map to pixels there. Estimate the on-screen separation in driver space (the
                    // view half-span maps to half the viewport height) and say so when the pair is too close to
                    // compare side by side; the shot still shows the party's own icon.
                    float pixels = IconZoomLiveSeparation() * Screen.height / (2f * IconZoomFarHalfSpanUnits);
                    if (pixels < IconZoomFarMinSeparationPixels)
                        Log.Message($"[LivingWorld:ui] iconzoom far: shot labels 'party icon only' - the pair is about {pixels:F0} px apart, under the {IconZoomFarMinSeparationPixels:F0} px two-icon comparison minimum (vanilla icons are 30 px * draw size)");
                }
            }
            if (close)
            {
                // R1: prove the angle THIS party's close draw actually passes to the renderer in THIS frame: arm the
                // tour-only probe now (reset at the settled zoom) and wait for a fresh zero-transition draw of it.
                if (!iconProbeArmed)
                {
                    IconZoomQuadProbe.Arm(iconZoomParty);
                    iconProbeArmed = true;
                    Log.Message($"[LivingWorld:ui] iconzoom close: armed the quad probe for '{iconZoomParty.Label}' at frame {Time.frameCount}");
                }
                if (float.IsNaN(IconZoomQuadProbe.Angle) || IconZoomQuadProbe.TransitionPct > 0.0001f)
                {
                    // N3: once armed, a settle timeout must blame the missing record, not the zoom. N10: the outer
                    // repaint timeout names the same pending reason.
                    problem = "no zero-transition draw of the staged party was recorded";
                    tourPendingReason = problem;
                    nextFrame = poll;
                    return;
                }
                Require(IconZoomQuadProbe.Angle == IconZoomExpectedAngle,
                    $"the staged party's close-zoom quad was drawn at rotationAngle {IconZoomQuadProbe.Angle:F1}, expected {IconZoomExpectedAngle:F1}");
                Log.Message($"[LivingWorld:ui] iconzoom angle: the staged party's quad was drawn at rotationAngle {IconZoomQuadProbe.Angle:F1} " +
                            $"(frame {IconZoomQuadProbe.Frame}, rawTransitionPct {IconZoomQuadProbe.TransitionPct:F4}, records {IconZoomQuadProbe.Records}; " +
                            $"expected {IconZoomExpectedAngle:F1} independent of the production constant)");
                // N7: the close assertion is done - disarm now so the far step and every later step run unpatched;
                // the fixture cleanup's Disarm stays as the fallback for an aborted close step.
                IconZoomQuadProbe.Disarm();
                iconProbeArmed = false;
            }
        };
        tourPendingReason = close ? "settling the world zoom to the closest level" : "settling the world zoom out to the expanding icons";
        nextFrame = poll;
    }

    private static void PickIconZoomPair()
    {
        // N6: never orphan a launched party on a re-pick - destroy it first, so the fixture cleanup's
        // iconZoomLaunched flag and the staged party agree.
        if (iconZoomLaunched && iconZoomParty is { } previous && !previous.Destroyed) previous.Destroy();
        iconZoomParty = null;
        iconZoomLaunched = false;
        iconZoomNeighbour = null;
        iconZoomTiles = float.MaxValue;
        iconZoomTileUnits = 0f;
        float best = float.MaxValue;
        foreach (WorldParty p in WorldParty.All.ToArray())
        {
            if (!WorldParty.VisibleOnLayer(p)) continue;
            foreach (WorldObject o in IconZoomCandidates())
            {
                if (o.Tile.Layer != p.Tile.Layer) continue;
                float d = Find.WorldGrid.ApproxDistanceInTiles(p.Tile, o.Tile);
                float score = d + (VanillaSettlement(o) ? 0f : 2f); // a plain vanilla town is the steadiest comparison; caravans move
                if (score < best)
                {
                    best = score;
                    iconZoomTiles = d;
                    iconZoomTileUnits = p.Tile.Layer.AverageTileSize;
                    iconZoomParty = p;
                    iconZoomNeighbour = o;
                }
            }
        }
    }

    private static IEnumerable<WorldObject> IconZoomCandidates()
    {
        foreach (Settlement s in Find.WorldObjects.Settlements)
            if (s.Spawned && !s.Destroyed && s.Tile.Valid && s.Faction is { Hidden: false, defeated: false })
                yield return s;
        foreach (Caravan c in Find.WorldObjects.Caravans)
            if (c.Spawned && !c.Destroyed && c.Tile.Valid && c.Faction is { Hidden: false, defeated: false })
                yield return c;
    }

    private static bool VanillaSettlement(WorldObject o) => o is Settlement && o.GetComponent<CompSettlementLife>() == null;

    /// <summary>Stage a merchant marching from a bare neighbour tile onto the nearest non-player town, one tile away (the step's adjacent-pair fallback, review R4).</summary>
    private static void LaunchIconZoomParty(string why)
    {
        Settlement town = null;
        float best = float.MaxValue;
        Map home = Find.AnyPlayerHomeMap;
        foreach (Settlement s in Find.WorldObjects.Settlements)
        {
            if (!s.Spawned || s.Destroyed || !s.Tile.Valid || s.Faction is not { Hidden: false, defeated: false } || s.Faction.IsPlayer) continue;
            float d = home == null ? 0f : Find.WorldGrid.ApproxDistanceInTiles(home.Tile, s.Tile);
            if (d < best)
            {
                best = d;
                town = s;
            }
        }
        Require(town != null, "no town to stage the icon zoom party beside");
        var around = new List<PlanetTile>();
        town.Tile.Layer.GetTileNeighbors(town.Tile, around);
        PlanetTile at = PlanetTile.Invalid;
        foreach (PlanetTile n in around)
            if (!Find.WorldObjects.AnyWorldObjectAt(n))
            {
                at = n;
                break;
            }
        Require(at.Valid, "no bare neighbour tile for the icon zoom party");
        iconZoomParty = WorldParty.Launch(LWPartyDefOf.LW_Merchants, town.Faction, null, town, at);
        iconZoomNeighbour = town;
        iconZoomTiles = Find.WorldGrid.ApproxDistanceInTiles(at, town.Tile);
        iconZoomTileUnits = town.Tile.Layer.AverageTileSize;
        iconZoomLaunched = true;
        Log.Message($"[LivingWorld:ui] iconzoom: {why}, launched {iconZoomParty.Label} of {town.Faction.Name} on tile {at} beside {town.Label}");
    }

    // ---- R4: the pair must sit inside the view half-span at the chosen zoom, apart, camera centred ----

    /// <summary>Why the staged pair cannot be shot at the chosen zoom, or null when it is frameable (review R4). In
    /// driver space, not Unity screen projection: the windowed test host proved WorldToScreenPoint unreliable there.
    /// The camera is centred because WorldCameraDriver.JumpTo snaps sphereRotation onto the party tile.</summary>
    private static string IconZoomFramingProblem(bool close)
    {
        // N9: judge the CURRENT DrawPos separation, not the tile distance cached at pick/launch time - the staged
        // merchant marches toward the town, and a cached gap outlives the positions it described.
        float units = IconZoomLiveSeparation();
        float halfSpan = close ? IconZoomCloseHalfSpanUnits : IconZoomFarHalfSpanUnits;
        if (units > halfSpan) return $"the pair is {units:F2} units apart, beyond the {halfSpan:F1} unit view half-span at this zoom";
        float floor = IconZoomSeparationFloor(iconZoomTileUnits);
        if (units < floor) return $"the pair is {units:F2} units apart, under the {floor:F2} unit comparison minimum (0.7 * average tile {iconZoomTileUnits:F2} + margin {IconZoomSeparationMarginUnits:F2})";
        Quaternion expected = Quaternion.Inverse(Quaternion.LookRotation(-Find.WorldGrid.GetTileCenter(iconZoomParty.Tile).normalized));
        float off = Quaternion.Angle(Find.WorldCameraDriver.sphereRotation, expected);
        if (off > 1f) return $"the camera is {off:F1} degrees off the jump that centres the staged party";
        return null;
    }

    /// <summary>N9: the pair's current separation from the objects' own DrawPos (the marching party interpolates
    /// between its tiles), measured per frame instead of from the tile distance cached at pick/launch time.</summary>
    private static float IconZoomLiveSeparation() =>
        iconZoomParty is { } party && iconZoomNeighbour is { } neighbour
            ? (party.DrawPos - neighbour.DrawPos).magnitude
            : float.MaxValue;

    // ---- R1/R2/N2: tour-only observation of the close-zoom quad angle ---------------------------------------
    // The probe is NOT a [HarmonyPatch] class any more (N2): LivingWorldStartup never sees it, so no other plan -
    // and normal play - is patched. Arm patches the two targets through the probe's own Harmony instance while
    // the icon-zoom close step runs; the fixture cleanup's Disarm unpatches the exact MethodInfos it patched.
    // The argument types are pinned, so an engine overload drift fails the step loudly instead of mispatching.

    /// <summary>The angle the tour expects the staged party's close-zoom quad to be drawn at - deliberately NOT a copy of
    /// WorldParty.CloseZoomRotation: comparing a record with the constant it was written from proves nothing (review R1).</summary>
    private const float IconZoomExpectedAngle = -90f;

    private static class IconZoomQuadProbe
    {
        private static readonly Harmony ProbeHarmony = new Harmony("urekd.livingworld.test.iconzoom-probe");
        private static MethodInfo partyDrawMethod;
        private static MethodInfo quadDrawMethod;
        private static bool patched;
        // N8: each install is tracked on its own, so a patch that throws rolls back whatever did install and
        // Disarm never skips a live hook.
        private static bool partyHooksInstalled;
        private static bool quadHooksInstalled;

        internal static WorldParty Target;
        internal static WorldParty Drawing;
        internal static bool Armed;
        internal static float Angle = float.NaN;
        internal static int Frame = -1;
        internal static float TransitionPct;
        internal static int Records;

        internal static void Arm(WorldParty party)
        {
            Target = party;
            Drawing = null;
            Armed = true;
            Angle = float.NaN;
            Frame = -1;
            TransitionPct = 0f;
            Records = 0;
            Patch();
        }

        internal static void Disarm()
        {
            Armed = false;
            Target = null;
            Drawing = null;
            Uninstall();
            patched = false;
        }

        /// <summary>N8: removes exactly the installs that were tracked; safe to call twice and after a partial
        /// failure (the second call finds nothing left to remove).</summary>
        private static void Uninstall()
        {
            if (partyHooksInstalled)
            {
                ProbeHarmony.Unpatch(partyDrawMethod, HarmonyPatchType.Prefix, ProbeHarmony.Id);
                ProbeHarmony.Unpatch(partyDrawMethod, HarmonyPatchType.Finalizer, ProbeHarmony.Id);
                partyHooksInstalled = false;
            }
            if (quadHooksInstalled)
            {
                ProbeHarmony.Unpatch(quadDrawMethod, HarmonyPatchType.Postfix, ProbeHarmony.Id);
                quadHooksInstalled = false;
            }
        }

        private static void Patch()
        {
            if (patched) return;
            partyDrawMethod = AccessTools.Method(typeof(WorldParty), nameof(WorldParty.Draw));
            // Pinned argument types (N2): the one 8-parameter DrawQuadTangentialToPlanet overload, not a name-only
            // lookup that an engine overload or signature drift could silently retarget.
            quadDrawMethod = typeof(WorldRendererUtility)
                .GetMethods(BindingFlags.Public | BindingFlags.Static)
                .SingleOrDefault(m => m.Name == nameof(WorldRendererUtility.DrawQuadTangentialToPlanet)
                    && m.GetParameters().Select(p => p.ParameterType).SequenceEqual(new[]
                    {
                        typeof(Vector3), typeof(float), typeof(float), typeof(Material),
                        typeof(float), typeof(bool), typeof(bool), typeof(MaterialPropertyBlock),
                    }));
            Require(partyDrawMethod != null && quadDrawMethod != null,
                "the icon-zoom probe cannot find its patch targets (WorldParty.Draw or the 8-argument DrawQuadTangentialToPlanet): engine drift");
            // N8: track each install; if the quad patch throws, roll back the party hooks that did install instead
            // of leaving them behind an untracked "patched == false".
            try
            {
                ProbeHarmony.Patch(partyDrawMethod,
                    prefix: new HarmonyMethod(typeof(IconZoomQuadProbe_PartyDraw), nameof(IconZoomQuadProbe_PartyDraw.Prefix)),
                    finalizer: new HarmonyMethod(typeof(IconZoomQuadProbe_PartyDraw), nameof(IconZoomQuadProbe_PartyDraw.Finalizer)));
                partyHooksInstalled = true;
                ProbeHarmony.Patch(quadDrawMethod,
                    postfix: new HarmonyMethod(typeof(IconZoomQuadProbe_Quad), nameof(IconZoomQuadProbe_Quad.Postfix)));
                quadHooksInstalled = true;
                patched = true;
            }
            finally
            {
                if (!patched) Uninstall();
            }
        }

        internal static void Record(float rotationAngle)
        {
            // Only the staged party's own draws, only under autotest (R1/R2); every other draw stays invisible.
            if (!Armed || !AutoTest.Active || Drawing == null || !ReferenceEquals(Drawing, Target)) return;
            Angle = rotationAngle;
            Frame = Time.frameCount;
            TransitionPct = ExpandableWorldObjectsUtility.RawTransitionPct;
            Records++;
        }
    }

    /// <summary>Marks which party's WorldParty.Draw is on the stack, so the quad probe can attribute draws per object (R1).
    /// N5: the Finalizer clears the marker even when Draw throws, so the next object's quad cannot be recorded as this party's.</summary>
    private static class IconZoomQuadProbe_PartyDraw
    {
        internal static void Prefix(WorldParty __instance)
        {
            if (IconZoomQuadProbe.Armed) IconZoomQuadProbe.Drawing = __instance;
        }

        internal static void Finalizer() => IconZoomQuadProbe.Drawing = null;
    }

    /// <summary>Records the rotationAngle the renderer actually receives for the staged party's quad - the defaulted 0 included (R1).</summary>
    private static class IconZoomQuadProbe_Quad
    {
        internal static void Postfix(float rotationAngle) => IconZoomQuadProbe.Record(rotationAngle);
    }
}