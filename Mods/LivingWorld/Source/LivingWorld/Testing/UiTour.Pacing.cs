using System.Collections.Generic;
using System.Linq;
using System.IO;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace LivingWorld.Testing
{
    /// <summary>
    /// The tour's pacing (task "test tooling", 2026-12-19). By default every step is held for StepSeconds (25)
    /// after "ready" so the external capturer in tools/uitour.sh can shoot from outside the game. With
    /// LIVINGWORLD_TOUR_SHOT_DIR set the tour captures each step itself instead: once the step is ready and its
    /// view has stood still for SettleSeconds (LIVINGWORLD_TOUR_SETTLE_SECONDS, default 1.0; a step may declare a
    /// longer floor at registration, see DeclareSettles), it takes one ScreenCapture screenshot into the
    /// directory, waits until the PNG is on disk and non-empty, logs "[LivingWorld:ui] shot n name file ms"
    /// (ms since ready) and advances at once. LIVINGWORLD_TOUR_TEXTURE_CAPTURE=1 swaps the deferred
    /// ScreenCapture.CaptureScreenshot for CaptureScreenshotAsTexture + EncodeToPNG on the same frame (no
    /// async write to wait for); a step that yields no PNG fails loudly there, never silently falling back.
    /// StepSeconds is then only the budget for settle+shot; a step that
    /// exceeds it fails loudly with the reason, never silently skipping a shot. The capture path reads nothing
    /// but the two camera transforms and the clock: no RNG, no world state.
    /// </summary>
    public static partial class UiTour
    {
        // Max hold per step (default 25 = the old behaviour); with a shot dir it is the settle+shot budget.
        internal static readonly float StepSeconds = EnvFloat("LIVINGWORLD_TOUR_STEP_SECONDS", 25f, min: 1f);
        // How long the view must stand still before the shot (consecutive frames without a visible move).
        internal static readonly float SettleSeconds = EnvFloat("LIVINGWORLD_TOUR_SETTLE_SECONDS", 1f, min: 0f);
        // When set, the tour shoots each step itself into this directory (NNN-<name>.png).
        private static readonly string ShotDir = EmptyToNull(System.Environment.GetEnvironmentVariable("LIVINGWORLD_TOUR_SHOT_DIR"));
        private static readonly string ShotDirFull = ShotDir == null ? null : Path.GetFullPath(ShotDir);
        // Optional shot variant (measured on lavapipe, 2026-12-20): encode the settled frame to PNG immediately
        // on the same tick instead of waiting for ScreenCapture.CaptureScreenshot's deferred write.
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
        private static float readyAt, viewMovedAt;
        private static int viewMoves;
        private static bool haveView;
        private static Vector3 prevMapPos, prevWorldPos, prevWorldLook;
        private static float prevMapSize;
        private static string shotFile;
        private static readonly Dictionary<string, float> minSettle = new Dictionary<string, float>();

        private static float EnvFloat(string name, float fallback, float min) =>
            float.TryParse(System.Environment.GetEnvironmentVariable(name), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out float value) && value >= min ? value : fallback;

        private static string EmptyToNull(string value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

        /// <summary>Declares a step's minimum view-still time before its shot (seconds); called from Build at registration.</summary>
        private static void DeclareSettle(string name, float seconds) => minSettle[name] = seconds;

        /// <summary>
        /// The steps that need longer than the default settle, by name (registration site in Build unless noted):
        /// map loads (town-healthy, town-sacked, hold-dialog switch the current map; their first repaint can
        /// precede the finished draw) and the world-view jumps (the globe camera eases to its target, slow under
        /// a software renderer). Steps registered in other partials that jump (followups, place-ruin, movement)
        /// are trace steps whose repaint is content-verified, so the default floor covers them.
        /// </summary>
        private static void DeclareSettles()
        {
            DeclareSettle("town-healthy", MapLoadSettle);
            DeclareSettle("town-sacked", MapLoadSettle);
            DeclareSettle("hold-dialog", MapLoadSettle);
            foreach (string name in new[]
            {
                "introduce-visitor", "world-warband", "world-warband-select", "world-siege", "world-siege-tab",
                "world-settlement", "world-settlement-peoples", "world-friends-inside", "arms-tab", "world-borders",
                "world-overlay-prosperity", "world-overlay-shortage", "world-overlay-war", "world-overlay-trade",
                "world-overlay-faiths", "world-road-gizmo", "world-road-built", "world-road-contract",
                "tributary-tab", "tribute-goods", "town-market-advice",
            })
                DeclareSettle(name, WorldJumpSettle);
        }

        private static float NeededSettle(string name) =>
            Mathf.Max(SettleSeconds, minSettle.TryGetValue(name, out float declared) ? declared : 0f);

        /// <summary>The view fingerprint moved beyond the thresholds since the last frame? (first sample after ready: yes).</summary>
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
        }

        /// <summary>Texture-capture variant: grab the settled frame now and encode it immediately on the same
        /// tick (no deferred write). Red-first: any step that yields no PNG fails loudly here, never silently
        /// falling back to ScreenCapture.CaptureScreenshot.</summary>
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