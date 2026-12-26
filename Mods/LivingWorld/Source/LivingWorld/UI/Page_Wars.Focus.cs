using System.Collections.Generic;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace LivingWorld
{
    /// <summary>The focus of one war, drawn under the war rows of the Wars page: every line comes from a record that exists,
    /// an ending shows only for a war that ended, and nothing here is saved.</summary>
    public partial class Page_Wars
    {
        /// <summary>The war whose focus is shown (-1 = none); the player's choice, kept for the session.</summary>
        private int focusedWarId = -1;

        /// <summary>The panel's own scroll position (a long retained history scrolls inside the panel).</summary>
        private Vector2 focusScroll;

        // The painted lines, reused until the focus, the war, the live facts or the language changes: the
        // timeline is formatted once per change, not on every pass.
        private WarFocus linesFor;
        private int linesWarId = -2, linesOwner = -2, linesClaimant = -2, linesDated = -1;
        private object linesLang;
        private List<FocusLine> lines;
        private List<FocusLine> heightLines;
        private float[] heightValues;
        private float heightWidth = -1f, heightValue;
        private object heightLang;

        /// <summary>The war with this id in the component's records, or null when none is focused or it left them.</summary>
        internal War FocusOf(LivingWorldComponent comp)
        {
            if (focusedWarId < 0 || comp?.wars == null) return null;
            foreach (War w in comp.wars)
                if (w != null && w.id == focusedWarId) return w;
            return null;
        }

        /// <summary>Shows the focus of this war, or hides it when it is already the focused one.</summary>
        internal void ToggleFocus(War w)
        {
            bool now = w != null && focusedWarId != w.id;
            focusedWarId = now ? w.id : -1;
            focusScroll = Vector2.zero;
        }

        /// <summary>One painted line of the focus panel and what a click on it does: a dated event jumps to its place, a
        /// repeated-town row to the live town or its recorded tile, and plain text has no action.</summary>
        internal readonly record struct FocusLine(string text, int chronicleId, int townId, PlanetTile tile);

        private const float FocusHead = 32f, FocusGap = 3f, FocusListFloor = 120f, FocusPanelGap = 6f;

        /// <summary>The content width the panel measures and draws at — the same number in both places.</summary>
        internal static float FocusWidth(float outerWidth) => outerWidth - 12f - 16f;

        /// <summary>The panel's lines for this war (empty when the war has nothing on record at all).</summary>
        internal List<FocusLine> FocusLines(LivingWorldComponent comp, War w)
        {
            var focus = WarFocus.Build(comp, w);
            if (focus == null) return new List<FocusLine>();
            // The live holder of each dated change-of-hands town and each repeated town's liveness change the painted
            // lines, so they join the reuse key.
            int datedSig = 0;
            foreach ((int townId, int ownerId, string _) in focus.DatedOwners) datedSig = datedSig * 31 + townId * 31 + ownerId;
            for (int i = 0; i < focus.RepeatedLive.Count; i++) datedSig = datedSig * 31 + (focus.RepeatedLive[i] ? 1 : 0);
            if (lines != null && ReferenceEquals(linesFor, focus) && linesWarId == w.id
                && linesOwner == focus.OwnerId && linesClaimant == focus.ClaimantId && linesDated == datedSig
                && ReferenceEquals(linesLang, LanguageDatabase.activeLanguage))
                return lines;
            var result = BuildLines(comp, w, focus);
            linesFor = focus;
            linesWarId = w.id;
            linesOwner = focus.OwnerId;
            linesClaimant = focus.ClaimantId;
            linesDated = datedSig;
            linesLang = LanguageDatabase.activeLanguage;
            return lines = result;
        }

        private List<FocusLine> BuildLines(LivingWorldComponent comp, War w, WarFocus focus)
        {
            var result = new List<FocusLine>();
            void Add(string text, int chronicleId = -1, int townId = -1, PlanetTile tile = default) => result.Add(new FocusLine(text, chronicleId, townId, tile));
            void AddArmsChain(ArmsChain chain)
            {
                ChronicleEntry deal = chain.deal;
                Add("LW_WarFocus_ArmsDeal".Translate(deal.placeName, deal.DateString).Resolve(), deal.id);
                if (chain.held > 0) Add(CountLabel.Of("LW_WarFocus_ArmsHeld", chain.held));
                if (chain.plundered > 0) Add(CountLabel.Of("LW_WarFocus_ArmsPlundered", chain.plundered));
                if (chain.captured > 0) Add(CountLabel.Of("LW_WarFocus_ArmsCaptured", chain.captured));
            }
            // The ending is read first: the account shown as the ending is not repeated as a timeline row.
            int endedAccount = -1;
            if (w.ended) endedAccount = ReadEnding(w).account?.id ?? -1;
            if (focus.Timeline.Count == 0 && focus.ReliefDeeds.Count == 0)
            {
                // An empty match says so: the record holds no event of this war, never a claim that nothing survived.
                Add("LW_WarFocus_None".Translate().Resolve());
            }
            else
            {
                var arms = new Dictionary<int, ArmsChain>();
                foreach (ArmsChain chain in focus.ArmsChains) arms[chain.deal.id] = chain;
                foreach (FocusEvent e in focus.Timeline)
                {
                    if (e.chronicleId == endedAccount) continue;
                    // A deal that is not exact, or fits several wars, keeps its plain row below.
                    if (arms.TryGetValue(e.chronicleId, out ArmsChain chain))
                    {
                        AddArmsChain(chain);
                        continue;
                    }
                    string date = comp.chronicle?.Get(e.chronicleId) is { } entry ? entry.DateString : string.Empty;
                    Add("LW_WarFocus_Event".Translate(date, e.text).Resolve(), e.chronicleId);
                }
                // The colony's own siege-breaking deeds naming this cause: dated rows of their own, shown only while the
                // cause names exactly one war, so they outlive a credit-ledger prune.
                foreach (FocusEvent e in focus.ReliefDeeds)
                {
                    string date = comp.chronicle?.Get(e.chronicleId) is { } entry ? entry.DateString : string.Empty;
                    Add("LW_WarFocus_Event".Translate(date, e.text).Resolve(), e.chronicleId);
                }
            }
            for (int i = 0; i < focus.RepeatedAttacks.Count; i++)
            {
                var (townId, place, count, tile) = focus.RepeatedAttacks[i];
                string name = place.NullOrEmpty() ? "#" + townId : place;
                // A gone town's row is labelled a historical location and jumps to its recorded tile only; a live town is
                // selected directly. With no tile left there is no jump, so no historical claim either.
                string key = focus.RepeatedLive[i] || !tile.Valid ? "LW_WarFocus_Repeated" : "LW_WarFocus_RepeatedGone";
                Add(key.Translate(name, count).Resolve(), -1, townId, tile);
            }
            // A change of hands the records date is labelled dated: the live owner below is printed only for the recorded
            // cause town and the towns the records date a change on; every other named town gets its date alone.
            var dated = new Dictionary<int, (string place, int chronicleId)>();
            foreach (FocusEvent e in focus.Timeline)
                if (WarFocus.ChangesHands(e.defName) && e.worldObjectId >= 0)
                    dated[e.worldObjectId] = (e.placeName.NullOrEmpty() ? "#" + e.worldObjectId : e.placeName, e.chronicleId);
            foreach ((int townId, var known) in dated)
            {
                string date = comp.chronicle?.Get(known.chronicleId) is { } entry ? entry.DateString : string.Empty;
                Add("LW_WarFocus_DatedChange".Translate(known.place, date).Resolve());
            }
            // The claim and the owner are separate live facts about the recorded cause town, printed as separate lines.
            if (focus.CauseTownId >= 0 && WarFocus.FindLiveObject(focus.CauseTownId) is Settlement town)
            {
                string place = town.Label;
                if (focus.ClaimantId >= 0 && comp.FactionById(focus.ClaimantId) is Faction claimant)
                    Add("LW_WarFocus_Claim".Translate(claimant.Name, place).Resolve());
                if (focus.OwnerId >= 0 && comp.FactionById(focus.OwnerId) is Faction owner)
                    Add("LW_WarFocus_Owner".Translate(owner.Name, place).Resolve());
            }
            // The live holder of every other dated change-of-hands town, by the captured town's id: read
            // live in RefreshLive, and never the claim.
            foreach ((int townId, int ownerId, string place) in focus.DatedOwners)
                if (ownerId >= 0 && comp.FactionById(ownerId) is Faction owner)
                    Add("LW_WarFocus_Owner".Translate(owner.Name, place).Resolve());
            foreach (int credit in focus.Reliefs)
                Add("LW_WarFocus_Relief".Translate(CountLabel.Of("LW_WarFocus_Sieges", credit)).Resolve());
            // The gap describes the difference between the two recorded counters: both are stated, and
            // nothing is claimed about what the record does not show.
            if (focus.WarBattles != focus.RecordedAttacks)
                Add("LW_WarFocus_Gap".Translate(CountLabel.Of("LW_WarFocus_Battles", focus.WarBattles),
                    CountLabel.Of("LW_WarFocus_Attacks", focus.RecordedAttacks)).Resolve());
            // The end: only a war that ended shows one, and then only its own matching account.
            if (w.ended)
            {
                var (ending, hasAccount) = EndingLine(w);
                if (hasAccount) Add("LW_WarFocus_Ended".Translate(ending).Resolve());
                else Add("LW_WarFocus_NoEnd".Translate().Resolve());
            }
            return result;
        }

        /// <summary>The measured height of every line at this width, measured once per (lines, width, language) and reused by
        /// the panel's height and by its rows.</summary>
        private float[] LineHeights(List<FocusLine> focusLines, float width)
        {
            if (heightValues != null && ReferenceEquals(heightLines, focusLines) && heightValues.Length == focusLines.Count
                && heightWidth == width && ReferenceEquals(heightLang, LanguageDatabase.activeLanguage))
                return heightValues;
            var values = new float[focusLines.Count];
            float total = 0f;
            for (int i = 0; i < focusLines.Count; i++)
            {
                values[i] = Text.CalcHeight(focusLines[i].text, width);
                total += values[i] + FocusGap;
            }
            heightValues = values;
            heightLines = focusLines;
            heightWidth = width;
            heightLang = LanguageDatabase.activeLanguage;
            heightValue = FocusHead + 6f + total;
            return values;
        }

        /// <summary>The height of the lines at this width (the width the panel draws at, measured the same way).</summary>
        internal float FocusHeight(List<FocusLine> focusLines, float width)
        {
            LineHeights(focusLines, width);
            return heightValue;
        }

        /// <summary>Paints the panel inside the body rect it was given, constrained and scrolled so long histories are
        /// reachable; records the lines for the tour's repaint trace.</summary>
        internal void DrawFocus(Rect rect, LivingWorldComponent comp, War w, List<FocusLine> focusLines, List<string> painted)
        {
            Widgets.DrawMenuSection(rect);
            float width = FocusWidth(rect.width);
            Text.Font = GameFont.Medium;
            Widgets.Label(new Rect(rect.x + 6f, rect.y + 4f, width + 16f, 24f), "LW_WarFocus_Title".Translate(w.nameA, w.nameB));
            Text.Font = GameFont.Small;
            float[] heights = LineHeights(focusLines, width);
            float contentTop = rect.y + FocusHead;
            float contentHeight = rect.height - FocusHead - 6f;
            float content = 0f;
            foreach (float h in heights) content += h + FocusGap;
            bool scrollable = content > contentHeight;
            if (scrollable)
            {
                focusScroll.y = Mathf.Clamp(focusScroll.y, 0f, Mathf.Max(0f, content - contentHeight));
                Widgets.BeginScrollView(new Rect(rect.x + 6f, contentTop, width + 16f, contentHeight), ref focusScroll,
                    new Rect(0f, 0f, width + 16f, content));
            }
            float y = 0f;
            // Inside the scroll view the rows are laid out in content space (the view translates them); outside, absolutely.
            Rect window = scrollable ? new Rect(focusScroll.x, focusScroll.y, width + 16f, contentHeight) : rect;
            for (int i = 0; i < focusLines.Count; i++)
            {
                FocusLine line = focusLines[i];
                float h = heights[i];
                var row = scrollable ? new Rect(0f, y, width, h) : new Rect(rect.x + 6f, contentTop + y, width, h);
                Widgets.Label(row, line.text);
                bool visible = window.Contains(row.min) && row.max.y <= window.yMax && row.xMax <= window.xMax;
                if (painted != null && visible)
                {
                    painted.Add(line.text);
                    // The tour clicks real rows: record where the dated rows and the repeated-town rows were painted,
                    // during expected repaints only.
                    if (line.chronicleId >= 0) Testing.UiTour.NoteWarFocusRow(line.chronicleId, GUIUtility.GUIToScreenPoint(row.center));
                    else if (line.townId >= 0) Testing.UiTour.NoteWarFocusTownRow(line.townId, GUIUtility.GUIToScreenPoint(row.center));
                }
                // A click acts on the retained ids, revalidated against the world now; plain text gets no action, and every
                // actionable row highlights under the pointer.
                if (line.chronicleId >= 0 || line.townId >= 0)
                {
                    if (Mouse.IsOver(row)) Widgets.DrawHighlight(row);
                    if (Widgets.ButtonInvisible(row, doMouseoverSound: false))
                    {
                        using var random = Rand.Block(0);
                        if (line.townId >= 0) OpenTownRecords(line.townId, line.tile);
                        else JumpToEntry(comp, line.chronicleId);
                    }
                }
                y += h + FocusGap;
            }
            if (scrollable) Widgets.EndScrollView();
        }

        /// <summary>What a repeated-town row acts on, resolved now: the live town and its dated records while the town is
        /// there, its last recorded tile when the town object is gone, and nothing when neither survives.</summary>
        internal static bool TryRepeatedTarget(int townId, PlanetTile tile, out GlobalTargetInfo target, out bool liveTown)
        {
            target = default;
            liveTown = false;
            if (WarFocus.FindLiveObject(townId) is { Spawned: true } wo && Territory.LayerOf(wo.Tile) != null)
            {
                target = new GlobalTargetInfo(wo);
                liveTown = true;
                return true;
            }
            if (Territory.LayerOf(tile) != null)
            {
                target = new GlobalTargetInfo(tile);
                return true;
            }
            return false;
        }

        /// <summary>Opens the place behind a repeated-attack row: the story of the live town while it is there, the recorded
        /// tile alone when the town is gone, and no action when nothing of it survives.</summary>
        internal static void OpenTownRecords(int townId, PlanetTile tile)
        {
            if (!TryRepeatedTarget(townId, tile, out GlobalTargetInfo target, out bool liveTown) || liveTown && TownLink.Open(target.WorldObject)) return;
            CameraJumper.TryJumpAndSelect(target);
        }

        /// <summary>The target of a dated entry, resolved at click time: false when the record was pruned
        /// or replaced, true with the live place or, failing that, the validated historical tile.</summary>
        internal static bool EntryTarget(LivingWorldComponent comp, int chronicleId, out GlobalTargetInfo target)
        {
            target = default;
            if (comp?.chronicle?.Get(chronicleId) is not { } entry) return false;
            return WarFocus.TryJumpTarget(entry.worldObjectId, entry.tile, out target);
        }

        /// <summary>Jumps to a dated entry: the record is re-read at click time and rejected when it was pruned or
        /// replaced; the target is the live place or, failing that, the validated historical tile.</summary>
        private static void JumpToEntry(LivingWorldComponent comp, int chronicleId)
        {
            if (EntryTarget(comp, chronicleId, out GlobalTargetInfo target))
                CameraJumper.TryJumpAndSelect(target);
        }
    }
}