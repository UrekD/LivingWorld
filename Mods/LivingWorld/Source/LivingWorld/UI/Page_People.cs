using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace LivingWorld
{
    /// <summary>Notable people, their deeds and invitations to known parents.</summary>
    public partial class Page_People : ChroniclePage
    {
        private const float RowHeight = 64f, ActionBand = 24f, AcquaintanceBand = 22f, InviteColumn = 152f, NarrowWidth = 780f;
        private const float HeaderHeight = 48f, StatusBand = 22f, CompactHeaderWidth = 638f, DeedHeight = 52f;
        private Vector2 scroll;
        private int scrollToFigure = -1;
        /// <summary>The person the last link led to, marked in both lists until the page is opened anew; and one without a row in the
        /// group, whom the main list takes in for as long.</summary>
        private int markedFigure = -1, strayFigure = -1;

        internal readonly record struct PersonRow(Figure Figure, Rect Bounds, (string summary, string full) Acquaintances, string VisitHistory)
        {
            internal Rect VisitBounds
            {
                get
                {
                    Rect inner = Bounds.ContractedBy(6f);
                    float bands = HeaderBottom(Bounds.width, Figure.role) + (Acquaintances.summary != null ? AcquaintanceBand : 0f);
                    float top = inner.y + Mathf.Max(DeedHeight, bands);
                    return new Rect(inner.x + 56f, top, VisitWidth(Bounds.width), inner.yMax - top);
                }
            }
        }

        public override string Label => "LW_Tab_People".Translate();

        internal static void ConfirmInvite(int figureId)
        {
            string description = Invitations.Description(figureId);
            if (description != null)
                Find.WindowStack.Add(Dialog_MessageBox.CreateConfirmation(description, () => Invitations.Invite(figureId)));
        }

        internal void ScrollToFigure(int figureId)
        {
            scrollToFigure = markedFigure = figureId;
            strayFigure = -1;
        }

        public override void OnOpen() => markedFigure = strayFigure = -1;

        private bool InMainList(LivingWorldComponent comp, Figure f) => f.id == strayFigure || !Figures.UnmetHeir(comp, f);

        internal static (Rect action, Rect pin, Rect jump) InviteHitRects(Rect row, float contentWidth)
        {
            Rect inner = row.ContractedBy(6f);
            bool narrow = contentWidth < NarrowWidth;
            float pinX = Mathf.Min(inner.x + 602f, inner.xMax - 24f - (narrow ? 0f : InviteColumn + 6f));
            pinX = Mathf.Max(inner.x + 1f, pinX);
            Rect pin = new Rect(pinX, inner.y, Mathf.Max(1f, Mathf.Min(24f, inner.xMax - pinX)), 24f);
            float actionWidth = narrow ? 100f : InviteColumn;
            float actionX = narrow ? inner.x : Mathf.Max(pin.xMax + 1f, inner.xMax - InviteColumn);
            var action = new Rect(actionX, narrow ? row.yMax - ActionBand : inner.y,
                Mathf.Max(1f, Mathf.Min(actionWidth, inner.xMax - actionX)), ActionBand);
            var jump = new Rect(row.x, row.y, Mathf.Max(1f, pin.x - row.x), narrow ? row.height - ActionBand : row.height);
            return (action, pin, jump);
        }

        private static bool CompactHeader(float width, FigureRole role) => width < CompactHeaderWidth && role != FigureRole.Kin;

        private static float HeaderBottom(float width, FigureRole role) => HeaderHeight + (CompactHeader(width, role) ? StatusBand : 0f);

        internal static (Rect status, Rect visits, Rect pin) FigureControls(Rect row, FigureRole role)
        {
            Rect inner = row.ContractedBy(6f);
            float x = inner.x + 56f;
            bool kin = role == FigureRole.Kin;
            Rect pin = kin ? InviteHitRects(row, row.width).pin : new Rect(Mathf.Min(x + 546f, inner.xMax - 24f), inner.y, 24f, 24f);
            if (CompactHeader(row.width, role))
            {
                float labelWidth = Mathf.Max(1f, (inner.width - 4f) / 2f);
                float y = inner.y + HeaderHeight;
                return (new Rect(inner.x, y, labelWidth, StatusBand), new Rect(inner.xMax - labelWidth, y, labelWidth, StatusBand), pin);
            }
            float statusX = kin ? Mathf.Max(x, pin.x - 136f) : x + 410f;
            return (new Rect(statusX, inner.y, 130f, StatusBand),
                new Rect(statusX, inner.y + StatusBand, kin ? Mathf.Max(1f, pin.x - statusX) : 160f, StatusBand), pin);
        }

        public override void Draw(Rect rect)
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            List<RulerRow> rulers = ShownRulers(comp);
            float groupWidth = Mathf.Max(1f, rect.width - 16f);
            FollowLinkToGroup(comp, rulers, groupWidth);
            List<Figure> people = comp.figures.FindAll(f => InMainList(comp, f));
            // With nobody in the main list the open group takes the room under the hint.
            float rulerHeight = RulersHeight(rulers, groupWidth, people.Count > 0 ? 0f : rect.height - HintHeight - RulerHeaderHeight);
            Rect peopleRect = rect;
            if (rulerHeight > 0f) peopleRect.height = Mathf.Max(1f, rect.height - rulerHeight - 6f);
            if (people.Count == 0)
            {
                scrollToFigure = -1;
                Widgets.Label(peopleRect, "LW_People_EmptyHint".Translate());
            }
            else
            {
                var (view, rows) = Layout(peopleRect, comp, people);
                bool narrow = view.width < NarrowWidth;
                bool traceRepaint = Testing.UiTour.ExpectsTraceRepaint(this);
                InviteReadSnapshot snapshot = null;
                int now = Find.TickManager.TicksGame;
                Widgets.BeginScrollView(peopleRect, ref scroll, view);
                foreach (PersonRow row in rows)
                {
                    bool kin = row.Figure.role == FigureRole.Kin;
                    bool fullyVisible = traceRepaint && row.Bounds.yMin >= scroll.y && row.Bounds.yMax <= scroll.y + peopleRect.height;
                    DrawFigure(comp, row, view.width, narrow && kin, fullyVisible);
                    if (!kin) continue;
                    snapshot ??= InviteReadSnapshot.Capture(comp);
                    DrawInvite(row.Figure, row.Bounds, view.width, narrow, snapshot, now);
                }
                Widgets.EndScrollView();
            }
            if (rulers.Count > 0)
                DrawRulers(new Rect(rect.x, peopleRect.yMax + 6f, rect.width, rulerHeight), rulers);
        }

        internal (Rect view, IEnumerable<PersonRow> rows) Layout(Rect rect, LivingWorldComponent comp, List<Figure> people = null)
        {
            List<Figure> list = people ?? comp.figures.FindAll(f => InMainList(comp, f));
            // Sworn avengers first: they are coming for someone.
            list.SortBy(f => f.FeudOpen && f.Alive ? 0 : f.status == FigureStatus.Active ? 1 : 2, f => -(f.visits + f.deeds.Count));
            float width = Mathf.Max(1f, rect.width - 16f);
            bool narrow = width < NarrowWidth;
            var offsets = new float[list.Count + 1];
            var acquaintances = new (string summary, string full)[list.Count];
            var visitHistories = new string[list.Count];
            Dictionary<int, string> colonistNames = null;
            bool showVisitDetails = KnownVoices.CanRead(out var live) && live == comp;
            int now = showVisitDetails ? SimClock.TicksAbs : -1;
            for (int i = 0; i < list.Count; i++)
            {
                Figure figure = list[i];
                float bands = HeaderBottom(width, figure.role);
                float height = RowHeight + bands - HeaderHeight + (narrow && figure.role == FigureRole.Kin ? ActionBand : 0f);
                if (showVisitDetails && figure.role is (FigureRole.Traveller or FigureRole.Merchant))
                {
                    if (figure.friends is { Count: > 0 })
                        acquaintances[i] = AcquaintanceText(figure, colonistNames ??= ColonistNames());
                    if (acquaintances[i].summary != null)
                    {
                        bands += AcquaintanceBand;
                        height += AcquaintanceBand;
                    }
                    visitHistories[i] = VisitHistoryText(figure, now);
                }
                else if (Figures.HeldLine(figure) is string held)
                    visitHistories[i] = showVisitDetails && VisitHistoryText(figure, now) is string visits ? held + "\n" + visits : held;
                if (visitHistories[i] is string history)
                {
                    GameFont previous = Text.Font;
                    Text.Font = GameFont.Small;
                    try { height += Mathf.Max(0f, DeedHeight - bands) + Mathf.Ceil(Text.CalcHeight(history, VisitWidth(width))); }
                    finally { Text.Font = previous; }
                }
                offsets[i + 1] = offsets[i] + height;
                if (list[i].id == scrollToFigure)
                    scroll.y = Mathf.Clamp(offsets[i], 0f, Mathf.Max(0f, offsets[i + 1] - rect.height / 2f));
            }
            if (scrollToFigure != -1) scroll.y = Mathf.Min(scroll.y, Mathf.Max(0f, offsets[^1] - rect.height));
            scrollToFigure = -1;
            var view = new Rect(0f, 0f, width, offsets[^1]);
            return (view, VisibleRows());

            // The widget can update scroll.y before consuming the rows.
            IEnumerable<PersonRow> VisibleRows()
            {
                int first = Array.BinarySearch(offsets, scroll.y);
                if (first < 0) first = ~first - 1;
                for (int i = Mathf.Max(0, first); i < list.Count && offsets[i] < scroll.y + rect.height; i++)
                    yield return new PersonRow(list[i], new Rect(0f, offsets[i], width, offsets[i + 1] - offsets[i] - 4f), acquaintances[i], visitHistories[i]);
            }
        }

        private static float VisitWidth(float width) => Mathf.Max(1f, width - 68f);

        private static string VisitHistoryText(Figure figure, int now)
        {
            string Date(int tick) => tick >= 0 && tick <= now ? GenDate.DateFullStringAt(tick, Vector2.zero) : null;
            string first = Date(figure.firstColonyVisitAbs);
            string last = figure.lastColonyVisitAbs >= figure.firstColonyVisitAbs ? Date(figure.lastColonyVisitAbs) : null;
            string history = first == null ? null : "LW_People_FirstVisit".Translate(first).Resolve();
            if (last != null && last != first)
            {
                string latest = "LW_People_LastVisit".Translate(last).Resolve();
                history = history == null ? latest : history + "\n" + latest;
            }
            if (history != null && figure.pawn is { Dead: false, Destroyed: false, Discarded: false, ageTracker: { } age })
                history = "LW_People_VisitWithAge".Translate(history, age.AgeBiologicalYears).Resolve();
            return history;
        }

        private static Dictionary<int, string> ColonistNames()
        {
            var names = new Dictionary<int, string>();
            foreach (Pawn pawn in PawnsFinder.AllMapsCaravansAndTravellingTransporters_Alive_FreeColonists)
                if (pawn.Name != null && !pawn.Dead && !pawn.Discarded) names[pawn.thingIDNumber] = pawn.LabelShort;
            return names;
        }

        private static (string summary, string full) AcquaintanceText(Figure figure, IReadOnlyDictionary<int, string> names)
        {
            var known = new List<string>();
            for (int i = 0; i < Math.Min(figure.friends.Count, Figures.MaxFriends); i++)
                if (names.TryGetValue(figure.friends[i], out string name)) known.Add(name);
            if (known.Count == 0) return default;
            string latest = known[^1];
            string summary = known.Count == 1 ? latest : "LW_Inspect_KnowsMore".Translate(latest, known.Count - 1).Resolve();
            return ("LW_Inspect_Knows".Translate(summary).Resolve(), "LW_Inspect_Knows".Translate(string.Join(", ", known)).Resolve());
        }

        private void DrawFigure(LivingWorldComponent comp, PersonRow person, float width, bool kinBand, bool fullyVisible)
        {
            var (f, row, acquaintances, history) = person;
            Widgets.DrawMenuSection(row);
            if (f.id == markedFigure) Widgets.DrawHighlightSelected(row);
            Rect inner = row.ContractedBy(6f);
            if (f.pawn != null && !f.pawn.Discarded && !f.pawn.Dead) Widgets.ThingIcon(new Rect(inner.x, inner.y, 48f, 48f), f.pawn);
            float x = inner.x + 56f;
            Faction fac = comp.FactionById(f.factionId);
            bool kin = f.role == FigureRole.Kin;
            var (action, _, kinJump) = kin ? InviteHitRects(row, width) : default;
            var (status, visits, pin) = FigureControls(row, f.role);
            Rect jump = kin ? kinJump : row;
            GlobalTargetInfo target = GlobalTargetInfo.Invalid;
            string jumpTip = null;
            bool targetRead = false;
            if (Mouse.IsOver(jump))
            {
                target = JumpTarget(f, out jumpTip);
                targetRead = true;
            }
            float nameRight = CompactHeader(width, f.role) ? pin.x : status.x;
            float nameWidth = Mathf.Clamp(nameRight - x - 4f, 1f, 400f);
            Text.Font = GameFont.Medium;
            Widgets.Label(new Rect(x, inner.y - 2f, nameWidth, 30f), f.name);
            Text.Font = GameFont.Small;
            GUI.color = fac?.Color ?? Color.gray;
            string roleLabel = $"{f.RoleLabel.CapitalizeFirst()} ({fac?.Name ?? "?"})";
            Widgets.Label(new Rect(x, inner.y + 26f, nameWidth, 22f), roleLabel);
            GUI.color = Color.white;
            string statusLabel = ("LW_People_Status_" + f.status).Translate().Resolve();
            Widgets.Label(status, statusLabel);
            FollowButton.Draw(pin, FollowKind.Figure, f.id, f.name);
            bool overPin = Mouse.IsOver(pin);
            Widgets.Label(visits, "LW_People_Visits".Translate(f.visits));
            bool overKnows = false;
            if (acquaintances.summary != null && inner.xMax - x >= 20f)
            {
                Rect knows = new Rect(x, inner.y + HeaderBottom(width, f.role), Mathf.Min(520f, inner.xMax - x), AcquaintanceBand);
                Widgets.Label(knows, acquaintances.summary.Truncate(knows.width));
                overKnows = Mouse.IsOver(knows);
                TooltipHandler.TipRegion(knows, acquaintances.full + (target.IsValid ? "\n\n" + jumpTip : ""));
            }
            Rect visit = default;
            if (history != null)
            {
                visit = person.VisitBounds;
                Widgets.Label(visit, history);
                if (fullyVisible)
                    Testing.UiTour.TraceRepaint(this, new[] { f.name, roleLabel, statusLabel, history });
            }
            float deedX = kin ? pin.xMax + 10f : x + 580f;
            float deedRight = kin && !kinBand ? action.x - 4f : inner.xMax;
            if (deedRight - deedX >= 40f)
            {
                float deedBottom = history != null ? visit.yMin : inner.yMax - (kinBand ? ActionBand : 0f);
                Rect deed = new Rect(deedX, inner.y, deedRight - deedX, deedBottom - inner.y);
                if (f.FeudOpen && f.Alive)
                {
                    GUI.color = ColorLibrary.RedReadable;
                    Widgets.Label(deed, "LW_Inspect_Sworn".Translate(f.nemesisName, f.avenges ?? "?"));
                    GUI.color = Color.white;
                }
                else if (f.deeds.Count > 0 && comp.chronicle.Get(f.deeds[f.deeds.Count - 1]) is ChronicleEntry last)
                {
                    Text.Font = GameFont.Tiny;
                    Widgets.Label(deed, last.text);
                    Text.Font = GameFont.Small;
                }
            }
            if (target.IsValid && Mouse.IsOver(jump))
            {
                Widgets.DrawHighlight(row);
                if (!overKnows && !overPin) TooltipHandler.TipRegion(jump, jumpTip);
            }
            if (Widgets.ButtonInvisible(jump, doMouseoverSound: target.IsValid))
            {
                if (!targetRead) target = JumpTarget(f, out jumpTip);
                if (target.IsValid) MainTabWindow_Chronicle.Jump(target);
            }
        }

        private static GlobalTargetInfo JumpTarget(Figure f, out string tip)
        {
            tip = null;
            if (f.pawn is { Spawned: true })
            {
                tip = "LW_People_JumpPerson".Translate().Resolve();
                return f.pawn;
            }
            if (Find.World == null || Find.WorldSelector == null) return GlobalTargetInfo.Invalid;
            if (LivingWorldComponent.WorldObjectById(f.homeId) is Settlement { Spawned: true, Destroyed: false } home)
            {
                if (!WorldParty.VisibleOnLayer(home)) return GlobalTargetInfo.Invalid;
                tip = "LW_People_JumpHome".Translate().Resolve();
                return home;
            }
            if (f.pawn == null) return GlobalTargetInfo.Invalid;
            foreach (WorldParty party in WorldParty.All)
            {
                if (party.Destroyed || (party.lw_figureId != f.id && !party.Passengers.Contains(f.pawn))) continue;
                if (!WorldParty.VisibleOnLayer(party)) continue;
                tip = "LW_People_JumpGroup".Translate().Resolve();
                return party;
            }
            Caravan caravan = f.pawn.GetCaravan();
            if (caravan != null && WorldParty.VisibleOnLayer(caravan))
            {
                tip = "LW_People_JumpGroup".Translate().Resolve();
                return caravan;
            }
            return GlobalTargetInfo.Invalid;
        }

        private static void DrawInvite(Figure figure, Rect row, float width, bool narrow, InviteReadSnapshot snapshot, int now)
        {
            Rect action = InviteHitRects(row, width).action;
            string state = Invitations.RowState(figure, snapshot, now, out InviteBlock block, out string reason);
            Invitation expected = Invitations.Current;
            bool withdraw = expected?.figureId == figure.id && Invitations.Active && Invitations.Ready;
            bool enabled = withdraw || block == InviteBlock.None;
            string label = (withdraw ? "LW_Invite_Withdraw" : "LW_Invite_Button").Translate().Resolve();
            Color previous = GUI.color;
            if (!enabled) GUI.color *= Color.gray;
            bool clicked = Widgets.ButtonText(action, label, active: enabled);
            GUI.color = previous;
            if (clicked)
            {
                if (withdraw) Invitations.Withdraw(expected);
                else ConfirmInvite(figure.id);
            }
            if (!enabled && !reason.NullOrEmpty()) TooltipHandler.TipRegion(action, reason);
            if (state.NullOrEmpty()) return;
            Rect badge = narrow
                ? new Rect(action.xMax + 8f, action.y, Mathf.Max(1f, row.xMax - action.xMax - 14f), ActionBand)
                : new Rect(action.x, action.yMax + 2f, action.width, ActionBand);
            Text.Font = GameFont.Tiny;
            Widgets.Label(badge, state);
            Text.Font = GameFont.Small;
            TooltipHandler.TipRegion(badge, withdraw ? state : reason ?? state);
        }
    }
}
