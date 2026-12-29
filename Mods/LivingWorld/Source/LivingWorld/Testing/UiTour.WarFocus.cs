using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using UnityEngine.InputSystem;
using Verse;

namespace LivingWorld.Testing
{
    /// <summary>The war-focus tour steps: real clicks on the painted focus button and dated rows, each staging its own fixture
    /// preview.</summary>
    public static partial class UiTour
    {
        private static (Vector2 Position, bool Press)? focusClick;

        [HarmonyPatch]
        private static class WarFocusTour
        {
            private static bool Prepare() =>
                (GenCommandLine.TryGetCommandLineArg("livingworld-plan", out string plan) && !plan.NullOrEmpty()
                    ? plan : Environment.GetEnvironmentVariable("LIVINGWORLD_PLAN")) == "uitour";

            [HarmonyPostfix, HarmonyPatch(typeof(UiTour), nameof(Build))]
            private static void Register(bool __runOriginal)
            {
                // The first-run steps can lead the list; the map step is found by name.
                if (!__runOriginal || steps.FindIndex(s => s.name == "map") < 0
                    || firstTraceStep >= endTraceStep || endTraceStep > steps.Count) return;
                steps.Insert(endTraceStep++, ("war-focus", ShowWarFocus));
                steps.Insert(endTraceStep++, ("war-focus-ended", ShowWarFocusEnded));
                steps.Insert(endTraceStep++, ("war-focus-narrow", ShowWarFocusNarrow));
            }

            // Feed each transition to the host's regular input pass on its own frame, like every other tour click.
            [HarmonyPrefix, HarmonyPatch("RimWorldWaylith.Imgui.ImguiDispatch", "DispatchInput", MethodType.Normal)]
            private static void SendFocusClick()
            {
                if (focusClick is not { } click) return;
                InputSystem.QueueMouseButton(0, click.Press, click.Position);
                focusClick = click.Press ? (click.Position, false) : null;
            }
        }

        // Screen points where the Wars page painted each focus button and dated row, so the tour clicks the real widgets.
        private static readonly Dictionary<int, (Vector2 Point, bool Narrow)> warFocusButtons = new();

        internal static void NoteWarFocusButton(int warId, Vector2 screenPoint, bool narrow) => warFocusButtons[warId] = (screenPoint, narrow);

        internal static bool TryWarFocusButton(int warId, out Vector2 point, out bool narrow)
        {
            if (!warFocusButtons.TryGetValue(warId, out var known))
            {
                point = default;
                narrow = false;
                return false;
            }
            point = known.Point;
            narrow = known.Narrow;
            return true;
        }

        private static readonly Dictionary<int, Vector2> warFocusRows = new();

        internal static void NoteWarFocusRow(int chronicleId, Vector2 screenPoint) => warFocusRows[chronicleId] = screenPoint;

        internal static bool TryWarFocusRow(int chronicleId, out Vector2 point) => warFocusRows.TryGetValue(chronicleId, out point);

        private static readonly Dictionary<int, Vector2> warFocusTownRows = new();

        internal static void NoteWarFocusTownRow(int townId, Vector2 screenPoint) => warFocusTownRows[townId] = screenPoint;

        internal static bool TryWarFocusTownRow(int townId, out Vector2 point) => warFocusTownRows.TryGetValue(townId, out point);

        private static Settlement s_jumpTown;
        private static int s_jumpEntryId = -1;
        private static int s_repeatTownId = -1;
        private static PlanetTile s_repeatTile;
        private static float s_pollDeadline;
        private static float s_repeatArmAt;
        private static bool s_finalPanel;

        // The harness takes the shot 14 s after the step reports ready, so every click and proof runs before ready;
        // the jumps leave the page, so landings are polled from the frame loop and the page reopened between clicks.
        private const float PollGrace = 45f;

        private static void ReopenPage()
        {
            var button = DefDatabase<MainButtonDef>.GetNamed("LW_Chronicle");
            var window = (MainTabWindow_Chronicle)button.TabWindow;
            var pages = Traverse.Create(window).Field("pages").GetValue<List<ChroniclePage>>();
            int index = pages.FindIndex(p => p is Page_Wars);
            if (index < 0) throw new System.InvalidOperationException("war focus: the wars page is gone");
            Find.MainTabsRoot.SetCurrentTab(button, playSound: false);
            window.SelectPage(index);
        }

        /// <summary>Polls the entry row's jump from the frame loop; the step fails if the entry town is never selected.</summary>
        private static void PollEntryLanding()
        {
            if (focusClick is not null)
            {
                nextFrame = PollEntryLanding;
                return;
            }
            if (Time.realtimeSinceStartup > s_pollDeadline)
                throw new System.InvalidOperationException("war focus: the entry jump never selected the entry town");
            if (Find.WorldSelector.SingleSelectedObject is not Settlement selected || selected.ID != s_jumpTown.ID)
            {
                nextFrame = PollEntryLanding;
                return;
            }
            Log.Message("[ui-diag] entry jump verified: " + s_jumpTown.Label + " selected");
            MarkTraceVerified();
            // Only hide-world-then-open-page takes clicks on this host; repeat it before reopening so the repeat click lands alike.
            CameraJumper.TryHideWorld();
            ReopenPage();
            s_repeatArmAt = Time.realtimeSinceStartup;
            s_repeatPhase = 4; // arm the repeated press from inside a repaint, like the entry click
            nextFrame = null;
        }

        private static int s_repeatPhase;

        /// <summary>The repeated-town jump must land the camera on the recorded tile; then the page is reopened for the shot.</summary>
        private static void PollRepeatLanding()
        {
            if (focusClick is not null)
            {
                nextFrame = PollRepeatLanding;
                return;
            }
            Vector3 center = Find.WorldGrid.GetTileCenter(s_repeatTile);
            if (Time.realtimeSinceStartup > s_pollDeadline)
            {
                Vector3 cam = Find.WorldCameraDriver == null ? default : Find.WorldCameraDriver.CameraPosition;
                throw new System.InvalidOperationException(
                    $"war focus: the repeated row never landed on the recorded tile (camera {cam}, want {center})");
            }
            if (Find.WorldCameraDriver == null
                || Vector3.Dot(Find.WorldCameraDriver.CameraPosition.normalized, center.normalized) <= 0.999f)
            {
                nextFrame = PollRepeatLanding;
                return;
            }
            Log.Message($"[ui-diag] repeated-row landing verified at {s_repeatTile}");
            MarkTraceVerified();
            ReopenPage();
            s_finalPanel = true; // the reopened panel's next repaint readies the step
            nextFrame = null;
            Log.Message("[ui-diag] all jumps verified; step ready with the panel open for the shot");
        }

        // The phases feed the host's input pass one transition per repaint and verify the painted result on the next repaint.
        private static void ShowWarFocus()
        {
            if (!AutoTest.BridgeFiredForTour) { nextFrame = ShowWarFocus; return; }
            var (preview, _) = StageFocusPreview();
            var fixture = WarFocusFeature.Fixture();
            Log.Message($"[ui-diag] war-focus staged: open={fixture.Open.id} ended={fixture.Ended.id} town={fixture.OpenTown.Label} jump={fixture.JumpEntryId}");
            string repeated = "LW_WarFocus_Repeated".Translate(fixture.OpenTown.Label, 2).Resolve();
            string repeatedGone = "LW_WarFocus_RepeatedGone".Translate("Ashen Ford", 2).Resolve();
            string relief = "LW_WarFocus_Relief".Translate(CountLabel.Of("LW_WarFocus_Sieges", 2)).Resolve();
            string none = "LW_WarFocus_None".Translate().Resolve();
            s_finalPanel = false;
            s_repeatPhase = 0;
            int phase = 0;
            ExpectTraceRepaint(preview, rows =>
            {
                switch (phase)
                {
                    case 0:
                        if (!TryWarFocusButton(fixture.Open.id, out Vector2 point, out _)) return false;
                        focusClick = (new Vector2(point.x, Screen.height - point.y), true);
                        phase = 1;
                        Log.Message($"[ui-diag] phase0->1 press at {point}");
                        return false;
                    case 1: // the click lands on the next repaint (a double-dispatched press+release leaves nothing armed)
                        if (focusClick is { Press: true } press) focusClick = (press.Position, false);
                        phase = 2;
                        Log.Message("[ui-diag] phase1->2 release queued");
                        return false;
                    case 2:
                        if (!rows.Contains(repeated)) return false;
                        if (!rows.Contains(repeatedGone)) return false;
                        if (!rows.Any(r => r.Contains("had 6 battles") && r.Contains("still tells of 5 settlement attacks"))) return false;
                        if (!rows.Contains(relief)) return false;
                        if (rows.Contains(none) || rows.Any(r => r.StartsWith("Ended: ", StringComparison.Ordinal))) return false;
                        if (rows.Any(r => r.Contains("does not show"))) return false;
                        if (!TryWarFocusRow(fixture.JumpEntryId, out Vector2 entryAt)) return false;
                        if (!TryWarFocusTownRow(fixture.GoneTownId, out _)) return false;
                        // The historical-location proof is vacuous when the recorded tile is the live town's own.
                        if (fixture.GoneTile == fixture.OpenTown.Tile)
                            throw new System.InvalidOperationException("war focus: no second tile for the historical-location case");
                        s_jumpTown = fixture.OpenTown;
                        s_jumpEntryId = fixture.JumpEntryId;
                        s_repeatTownId = fixture.GoneTownId;
                        s_repeatTile = fixture.GoneTile;
                        ArmTraceVerification();
                        // A town an earlier step left selected would satisfy the landing proof vacuously.
                        Find.WorldSelector.ClearSelection();
                        focusClick = (new Vector2(entryAt.x, Screen.height - entryAt.y), true);
                        s_pollDeadline = Time.realtimeSinceStartup + PollGrace;
                        nextFrame = PollEntryLanding;
                        phase = 3;
                        Log.Message($"[ui-diag] phase2->3 entry press armed at {entryAt}");
                        return false;
                    default:
                        // Once the reopened page repainted, arm the repeated-row click from inside this repaint, then poll the landing.
                        if (s_repeatPhase == 4)
                        {
                            if (Time.realtimeSinceStartup < s_repeatArmAt + 1.5f) return false;
                            if (!TryWarFocusTownRow(s_repeatTownId, out Vector2 repeatAt))
                                throw new System.InvalidOperationException("war focus: the repeated-town row was not painted");
                            Log.Message($"[ui-diag] repeated press armed at {repeatAt}");
                            s_pollDeadline = Time.realtimeSinceStartup + PollGrace;
                            focusClick = (new Vector2(repeatAt.x, Screen.height - repeatAt.y), true);
                            s_repeatPhase = 5;
                            nextFrame = PollRepeatLanding;
                            return false;
                        }
                        return s_finalPanel;
                }
            });
        }

        // A narrow window moves the focus button to the metadata line; the page refuses a button that leaves its card
        // (Page_WarsMarkets.DrawWar).
        private const int NarrowScreenWidth = 880;

        private static void ShowWarFocusNarrow()
        {
            var (preview, _) = StageFocusPreview(NarrowScreenWidth);
            var fixture = WarFocusFeature.Fixture();
            int phase = 0;
            ExpectTraceRepaint(preview, rows =>
            {
                switch (phase)
                {
                    case 0:
                        if (!TryWarFocusButton(fixture.Open.id, out Vector2 point, out bool narrow)) return false;
                        if (!narrow) return false; // the row must really be the narrow layout, not a wide one
                        focusClick = (new Vector2(point.x, Screen.height - point.y), true);
                        phase = 1;
                        return false;
                    case 1:
                        if (focusClick is { Press: true } press) focusClick = (press.Position, false);
                        phase = 2;
                        return false;
                    default:
                        return rows.Any(r => r.Contains("had 6 battles"));
                }
            });
        }

        private static void ShowWarFocusEnded()
        {
            var (preview, _) = StageFocusPreview();
            var fixture = WarFocusFeature.Fixture();
            string noEnd = "LW_WarFocus_NoEnd".Translate().Resolve();
            int phase = 0;
            ExpectTraceRepaint(preview, rows =>
            {
                switch (phase)
                {
                    case 0:
                        if (!TryWarFocusButton(fixture.Ended.id, out Vector2 point, out _)) return false;
                        focusClick = (new Vector2(point.x, Screen.height - point.y), true);
                        phase = 1;
                        return false;
                    case 1:
                        if (focusClick is { Press: true } press) focusClick = (press.Position, false);
                        phase = 2;
                        return false;
                    default: // the ended war's own account, not the line an open war would print
                        return rows.Any(r => r.StartsWith("Ended: ", StringComparison.Ordinal)) && !rows.Contains(noEnd);
                }
            });
        }

        /// <summary>Stages the fixture preview over the Wars page, dropping stale points first; a nonzero width forces the narrow
        /// layout.</summary>
        private static (WarFocusPreview preview, TimeSpeed speed) StageFocusPreview(int screenWidth = 0)
        {
            if (TraceContext.Live == null) throw new InvalidOperationException("War focus requires a live world");
            CloseDialogs();
            Find.MainTabsRoot.EscapeCurrentTab(playSound: false);
            CameraJumper.TryHideWorld();
            var worldMode = Find.World.renderer.wantedMode;
            var screen = (UI.screenWidth, UI.screenHeight);
            var fixture = WarFocusFeature.Fixture();
            warFocusButtons.Clear();
            warFocusRows.Clear();
            warFocusTownRows.Clear();
            var button = DefDatabase<MainButtonDef>.GetNamed("LW_Chronicle");
            var window = (MainTabWindow_Chronicle)button.TabWindow;
            var pages = Traverse.Create(window).Field("pages").GetValue<List<ChroniclePage>>();
            int index = pages.FindIndex(p => p is Page_Wars);
            var page = pages[index];
            var preview = new WarFocusPreview(fixture.Wars, fixture.Log, fixture.Credits);
            var speed = Find.TickManager.CurTimeSpeed;
            HoldTraceFixture(() =>
            {
                try { Find.MainTabsRoot.EscapeCurrentTab(playSound: false); }
                finally
                {
                    pages[index] = page;
                    focusClick = null;
                    warFocusButtons.Clear();
                    warFocusRows.Clear();
                    warFocusTownRows.Clear();
                    Find.TickManager.CurTimeSpeed = speed;
                    Find.World.renderer.wantedMode = worldMode;
                    (UI.screenWidth, UI.screenHeight) = screen;
                }
            });
            Find.TickManager.CurTimeSpeed = TimeSpeed.Paused;
            if (screenWidth > 0) UI.screenWidth = screenWidth;
            pages[index] = preview;
            Find.MainTabsRoot.SetCurrentTab(button, playSound: false);
            window.SelectPage(index);
            return (preview, speed);
        }

        /// <summary>The page sees the fixture only while drawing: wars, log and credit ledger are swapped for the draw.</summary>
        private sealed class WarFocusPreview(List<War> wars, ChronicleLog log, List<SiegeCredit> credits) : Page_Wars
        {
            private bool checkedLayout;

            public override void Draw(Rect rect)
            {
                var comp = LivingWorldComponent.Instance;
                var saved = (comp.wars, comp.chronicle, comp.siegeCredits);
                (comp.wars, comp.chronicle, comp.siegeCredits) = (wars, log, credits);
                try
                {
                    base.Draw(rect);
                    if (checkedLayout) return;
                    var cache = new BornCache { pairs = new() };
                    for (int i = 0; i < 7; i++) cache.pairs.Add(new BornPair(i, "Hill League", i + 10, "River Compact"));
                    var wide = BornLayout(cache, 800f);
                    if (wide.Count != 25 || !ReferenceEquals(wide, BornLayout(cache, 800f))
                        || ReferenceEquals(wide, BornLayout(cache, 220f))
                        || cache.tokens.Any(t => t.rect.yMax > cache.height || t.rect.xMax > cache.width + 0.1f))
                        throw new InvalidOperationException("war focus: enemy link reuse or wrapping failed");
                    var line = BornLayout(cache, 800f);
                    if (line[0].rect.y == line[1].rect.y && line[1].rect.x < Text.CalcSize(line[0].text.TrimEnd()).x + 1f)
                        throw new InvalidOperationException("war focus: the names stick to the words before them");
                    checkedLayout = true;
                }
                finally { (comp.wars, comp.chronicle, comp.siegeCredits) = saved; }
            }
        }
    }

    /// <summary>Staged wars and jump targets built from records only — no RNG, no save key, nothing staged into the live world.</summary>
    internal sealed record WarFocusFixture(List<War> Wars, ChronicleLog Log, List<SiegeCredit> Credits, Settlement OpenTown,
        int JumpEntryId, int GoneTownId, PlanetTile GoneTile)
    {
        internal War Open => Wars[0];
        internal War Ended => Wars[1];
    }
}
