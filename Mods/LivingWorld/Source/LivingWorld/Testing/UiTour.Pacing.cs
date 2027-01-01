using System;
using System.Collections.Generic;
using System.Linq;
using System.IO;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace LivingWorld.Testing
{
    /// <summary>Pacing: steps held StepSeconds after ready for tools/uitour.sh; with LIVINGWORLD_TOUR_SHOT_DIR the tour settles, shoots,
    /// advances — StepSeconds is the settle+shot budget, exceeded steps fail; capture reads only camera transforms/clock. </summary>
    public static partial class UiTour
    {
        // Max hold per step; with a shot dir it is the settle+shot budget.
        internal static readonly float StepSeconds = EnvFloat("LIVINGWORLD_TOUR_STEP_SECONDS", 25f, min: 1f);
        // How long the view must stand still before the shot (consecutive frames without a visible move).
        internal static readonly float SettleSeconds = EnvFloat("LIVINGWORLD_TOUR_SETTLE_SECONDS", 1f, min: 0f);
        // When set, the tour shoots each step itself into this directory (NNN-<name>.png).
        private static readonly string ShotDir = EmptyToNull(System.Environment.GetEnvironmentVariable("LIVINGWORLD_TOUR_SHOT_DIR"));
        // True when the game shoots each step itself (a step then leaves the pacing to end it, never holds past it).
        internal static bool SelfShotMode => ShotDir != null;
        private static readonly string ShotDirFull = ShotDir == null ? null : Path.GetFullPath(ShotDir);
        // Optional shot variant: encode the settled frame to PNG immediately on the same tick instead of waiting for
        // ScreenCapture.CaptureScreenshot's deferred write.
        private static readonly bool TextureCapture = System.Environment.GetEnvironmentVariable("LIVINGWORLD_TOUR_TEXTURE_CAPTURE") == "1";

        // Floors for what a still frame cannot show: a map load needs render warm-up (the first repaint can
        // precede the finished draw under lavapipe), a world jump the globe camera's lerp tail (slow at low fps).
        private const float MapLoadSettle = 3f;
        private const float WorldJumpSettle = 2f;

        // View-still thresholds: a move beyond these counts as movement (world units; a cell is 1 unit).
        private const float PosEps = 0.01f;
        private const float SizeEps = 0.001f;
        private const float LookEps = 0.001f;

        private enum Pace { Idle, Settling, Shooting }

        private static Pace pace;
        private static float shotAskedAt;
        private static float readyAt, viewMovedAt;
        private static int viewMoves;
        private static bool haveView;
        private static Vector3 prevMapPos, prevWorldPos, prevWorldLook;
        private static float prevMapSize;
        private static string shotFile;
        private static readonly Dictionary<string, float> minSettle = new Dictionary<string, float>();
        private static int parkedStep = -1;
        private static int parkFrame = -1;
        private static Vector2 parkPoint;
        private static bool haveParkPoint;
        // Steps that ask for a tooltip on screen and move the pointer themselves; their shot may carry one.
        private static readonly HashSet<string> asksTooltip = new HashSet<string>
        {
            "orders-tip", "orders-ready-tip", "diplomacy-tooltip", "diplomacy-strength", "relations-tooltip",
            "town-tab-tips", "radio-tip", "distance-tip", "audit-roads", "overlay-ux",
        };
        // Steps whose fixture draws its own tooltip region off screen for timing (courier-*), never for the shot.
        private const string CourierPrefix = "courier-";
        // Hover, press, drag and legend fixtures (plus courier-*) keep the pointer where they put it.
        private static bool KeepsMouse(string name) =>
            name.Contains("hover", System.StringComparison.Ordinal)
            || name.Contains("press", System.StringComparison.Ordinal)
            || name.Contains("drag", System.StringComparison.Ordinal)
            || name.Contains("legend", System.StringComparison.Ordinal)
            || name.StartsWith(CourierPrefix, System.StringComparison.Ordinal);

        private static bool ShouldParkMouse(string name) => !asksTooltip.Contains(name) && !KeepsMouse(name);

        private static float EnvFloat(string name, float fallback, float min) =>
            float.TryParse(System.Environment.GetEnvironmentVariable(name), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float value) && value >= min ? value : fallback;

        private static string EmptyToNull(string value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

        /// <summary>Declares a step's minimum view-still time before its shot (seconds); called from Build at registration.</summary>
        private static void DeclareSettle(string name, float seconds) => minSettle[name] = seconds;

        /// <summary>Steps needing longer than the default settle: map loads (the first repaint can precede the finished draw) and
        /// world-view jumps (the globe camera eases to its target, slow under a software renderer).</summary>
        private static void DeclareSettles()
        {
            DeclareSettle("town-healthy", MapLoadSettle);
            DeclareSettle("town-sacked", MapLoadSettle);
            DeclareSettle("hold-dialog", MapLoadSettle);
            foreach (string name in new[]
            {
                "world-warband", "world-warband-select", "world-siege", "world-siege-tab",
                "world-settlement", "world-settlement-peoples", "world-friends-inside", "arms-tab", "world-borders",
                "world-overlay-prosperity", "world-overlay-shortage", "world-overlay-war", "world-overlay-trade",
                "world-overlay-faiths", "faith-tab", "world-road-gizmo", "world-road-built", "world-road-contract",
                "tributary-tab", "tribute-goods", "town-market-advice", "movement-smallraid", "movement-map-key-open",
            })
                DeclareSettle(name, WorldJumpSettle);
        }

        private static float NeededSettle(string name) =>
            Mathf.Max(SettleSeconds, minSettle.TryGetValue(name, out float declared) ? declared : 0f);

        /// <summary>True when the view fingerprint moved beyond the thresholds since the last frame (first sample after ready:
        /// yes).</summary>
        private static bool ViewMoved()
        {
            Vector3 mapPos = Vector3.zero, worldPos = Vector3.zero, worldLook = Vector3.zero;
            float mapSize = 0f;
            CameraDriver driver = Find.CameraDriver;
            if (driver != null)
            {
                mapPos = driver.MyCamera.transform.position;
                mapSize = driver.RootSize;
            }
            WorldCameraDriver world = Find.WorldCameraDriver;
            if (world != null)
            {
                worldPos = world.CameraPosition;
                worldLook = world.CurrentlyLookingAtPointOnSphere;
            }
            bool moved = !haveView
                || (mapPos - prevMapPos).sqrMagnitude > PosEps * PosEps
                || Mathf.Abs(mapSize - prevMapSize) > SizeEps
                || (worldPos - prevWorldPos).sqrMagnitude > PosEps * PosEps
                || (worldLook - prevWorldLook).sqrMagnitude > LookEps * LookEps;
            prevMapPos = mapPos;
            prevMapSize = mapSize;
            prevWorldPos = worldPos;
            prevWorldLook = worldLook;
            haveView = true;
            return moved;
        }

        /// <summary>Runs every frame from Update while a shot dir is set: withholds the advance until the view has
        /// stood still long enough, then shoots and advances; fails the step loudly when the budget runs out.</summary>
        private static void PaceUpdate()
        {
            if (pace == Pace.Idle) return;
            float now = Time.realtimeSinceStartup;
            string name = steps[step].name;
            if (now > readyAt + StepSeconds)
                throw new System.TimeoutException(pace == Pace.Settling
                    ? $"step {step} {name} did not settle and shoot within {StepSeconds:0.#} s of ready (view last moved {now - viewMovedAt:0.#} s ago, needs {NeededSettle(name):0.#} s of stillness)"
                    : $"step {step} {name}: screenshot {shotFile} was not written within {StepSeconds:0.#} s of ready");
            if (pace == Pace.Settling)
            {
                if (ViewMoved())
                {
                    viewMovedAt = now;
                    viewMoves++;
                    return;
                }
                if (now - viewMovedAt < NeededSettle(name)) return;
                // A parked shot must not carry a resting tooltip; the error names the step and tooltip text.
                if (ShouldParkMouse(name)) ReportStrayTooltips(name);
                shotFile = Path.Combine(ShotDirFull, $"{step:D3}-{name}.png");
                Log.Message($"[LivingWorld:ui] capture {step} {name} {shotFile} settled {now - viewMovedAt:0.##} s of {NeededSettle(name):0.##} s needed, view moved {viewMoves}x since ready, {(int)((now - readyAt) * 1000f)} ms{(TextureCapture ? " [texture]" : "")}");
                if (TextureCapture)
                {
                    CaptureTextureNow(shotFile, name, now);
                    pace = Pace.Idle;
                    nextAt = now; // advance on this tick
                    return;
                }
                ScreenCapture.CaptureScreenshot(shotFile);
                shotAskedAt = now;
                pace = Pace.Shooting;
                return;
            }
            if (File.Exists(shotFile) && new FileInfo(shotFile).Length > 0)
            {
                Log.Message($"[LivingWorld:ui] shot {step} {name} {shotFile} {(int)((now - readyAt) * 1000f)}");
                Log.Message($"[LivingWorld:ui] settle {step} {name} still {now - viewMovedAt:0.##} s of {NeededSettle(name):0.##} s needed, view moved {viewMoves}x since ready");
                pace = Pace.Idle;
                nextAt = now; // advance on this tick
            }
            else if (now > shotAskedAt + 10f)
            {
                // The engine lost one of 171 requests on a real PC while the game went on.
                Log.Message($"[LivingWorld:ui] capture {step} {name} asked again");
                ScreenCapture.CaptureScreenshot(shotFile);
                shotAskedAt = now;
            }
        }

        /// <summary>Park ordinary shots, then wait for a repaint that drew with the queued pointer.</summary>
        private static bool ParkIfOptedIn()
        {
            if (!ShouldParkMouse(steps[step].name)) return false;
            if (parkedStep == step && lastOnGuiFrame > parkFrame) return false;
            if (parkedStep != step)
            {
                ParkMouseForShot();
                parkedStep = step;
                parkFrame = Time.frameCount;
            }
            waitingForRepaint = true;
            nextAt = Time.realtimeSinceStartup + Mathf.Max(RepaintTimeout, tourRepaintGrace);
            return true;
        }

        /// <summary>Park the resting pointer on empty map so the shot cannot catch a tab tooltip. Queue the move through the
        /// input system (the draw rebuilds the backend mouse from Input.mousePosition); fail loudly if it does not take.</summary>
        private static void ParkMouseForShot()
        {
            // The queued move and Input.mousePosition share the bottom-up screen space, the GUI point does not.
            // The free point is already in whole-screen units, and a trace step parks from inside its panel's window:
            // GUIToScreenPoint would add that window's place and rest the pointer on one of its rows.
            Vector2 point = FreeMapPoint();
            Vector2 park = new Vector2(point.x * Prefs.UIScale, Screen.height - point.y * Prefs.UIScale);
            UnityEngine.InputSystem.InputSystem.QueueMouseMove(park);
            parkPoint = park;
            haveParkPoint = true;
            Vector3 got = Input.mousePosition;
            if (Mathf.Abs(got.x - park.x) > 1f || Mathf.Abs(got.y - park.y) > 1f)
                throw new System.InvalidOperationException($"mouse park did not take: queued {park}, Input.mousePosition reads {got}");
            if ((UI.MousePositionOnUIInverted - point).magnitude > 2f)
                throw new System.InvalidOperationException($"mouse park missed the free point {point}: the UI reads {UI.MousePositionOnUIInverted}");
            Log.Message($"[LivingWorld:ui] mouse park {step} {steps[step].name}: pointer {park}");
        }

        // Choose the first upper-map candidate with no window or expanded icon, clear of the lower button bar.
        private static Vector2 FreeMapPoint()
        {
            var blocked = new List<string>();
            foreach (var point in new[] { new Vector2(UI.screenWidth * 0.5f, UI.screenHeight * 0.3f),
                new Vector2(UI.screenWidth * 0.08f, UI.screenHeight * 0.55f), new Vector2(UI.screenWidth * 0.82f, UI.screenHeight * 0.3f) })
            {
                if (point.y >= UI.screenHeight * 0.75f)
                {
                    blocked.Add("button bar");
                    continue;
                }
                if (Find.WindowStack.GetWindowAt(point) is { } window)
                {
                    blocked.Add($"window {window.GetType().Name}");
                    continue;
                }
                var over = Find.WorldObjects?.AllWorldObjects?.FirstOrDefault(o => ExpandableWorldObjectsUtility.IsExpanded(o)
                    && ExpandableWorldObjectsUtility.ExpandedIconScreenRect(o).ExpandedBy(35f).Contains(point));
                if (over != null)
                {
                    blocked.Add($"expanded icon of {over.Label}");
                    continue;
                }
                return point;
            }
            // A covered map: prefer the top window's title line, then its outer margin.
            IList<Window> windows = Find.WindowStack.Windows;
            if (windows.Count > 0)
                return ParkOnWindow(windows[windows.Count - 1]);
            throw new System.InvalidOperationException($"step {step} {steps[step].name}: no empty map point to park the pointer on, all candidates blocked ({string.Join("; ", blocked)})");
        }

        private static Vector2 ParkOnWindow(Window window)
        {
            Rect rect = window.windowRect;
            string title = window.optionalTitle;
            float titleHeight = 25f;
            bool settings = window is Dialog_ModSettings;
            if (settings)
            {
                title = LoadedModManager.GetMod<LivingWorldMod>()?.SettingsCategory();
                titleHeight = 35f;
            }
            if (!title.NullOrEmpty())
            {
                GameFont oldFont = Text.Font;
                try
                {
                    if (settings) Text.Font = GameFont.Medium;
                    float titleLeft = rect.xMin + Window.StandardMargin;
                    float titleRight = titleLeft + Text.CalcSize(title).x;
                    // CloseButtonFor puts the small X at width-22; without it, use the right margin.
                    float closeLeft = window.doCloseX ? rect.xMax - 22f : rect.xMax - Window.StandardMargin;
                    float x = Mathf.Min(titleRight + 3f, closeLeft - 3f);
                    float y = rect.yMin + Window.StandardMargin + titleHeight * 0.5f;
                    Vector2 point = new Vector2(x, y);
                    if (x >= titleRight + 3f && x < closeLeft && rect.Contains(point)
                        && x >= 0f && x < UI.screenWidth && y >= 0f && y < UI.screenHeight)
                        return point;
                }
                finally
                {
                    Text.Font = oldFont;
                }
            }
            float maxX = Mathf.Max(0f, UI.screenWidth - 1f);
            float maxY = Mathf.Max(0f, Mathf.Min(UI.screenHeight - 1f, UI.screenHeight * 0.7f));
            return new Vector2(Mathf.Clamp(Mathf.Max(rect.xMin, 0f) + 3f, 0f, maxX),
                Mathf.Clamp(rect.center.y, 0f, maxY));
        }

        /// <summary>Texture-capture variant: grab the settled frame and encode it on the same tick; a step that yields no PNG fails
        /// loudly, never silently falling back.</summary>
        private static void CaptureTextureNow(string path, string name, float now)
        {
            Texture2D tex = ScreenCapture.CaptureScreenshotAsTexture();
            try
            {
                byte[] png = tex.EncodeToPNG();
                if (png == null || png.Length == 0)
                    throw new System.InvalidOperationException($"step {step} {name}: CaptureScreenshotAsTexture + EncodeToPNG produced no PNG bytes");
                File.WriteAllBytes(path, png);
                if (!File.Exists(path) || new FileInfo(path).Length == 0)
                    throw new System.InvalidOperationException($"step {step} {name}: texture PNG {path} was not written");
            }
            finally
            {
                UnityEngine.Object.Destroy(tex);
            }
            Log.Message($"[LivingWorld:ui] shot {step} {name} {path} {(int)((now - readyAt) * 1000f)}");
            Log.Message($"[LivingWorld:ui] settle {step} {name} still {now - viewMovedAt:0.##} s of {NeededSettle(name):0.##} s needed, view moved {viewMoves}x since ready");
        }

        /// <summary>The pacing config, logged once at tour start (Build).</summary>
        private static string PacingLine()
        {
            string mode = ShotDir == null
                ? $"hold {StepSeconds:0.#} s per step (external capture)"
                : $"self-shot into {ShotDirFull}, settle {SettleSeconds:0.#} s, budget {StepSeconds:0.#} s" + (TextureCapture ? ", texture capture (EncodeToPNG same frame)" : "");
            return $"[LivingWorld:ui] pacing: {mode}" + (minSettle.Count == 0 ? "" : ", declared: " + string.Join(" ", minSettle.Select(kv => $"{kv.Key}={kv.Value:0.#}")));
        }
    }
}
