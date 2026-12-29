using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;
using static LivingWorld.Testing.CommsAccessDealingsChecks;
using static LivingWorld.Testing.CommsHubChecks;

namespace LivingWorld.Testing;

/// <summary>Plan comms-towns: the Towns view of the Regional desk (list, pin, guards, no side effects).</summary>
internal static class CommsTownsChecks
{
    internal const string TownsPlan = "comms-towns";
    internal const string TownsLabel = "Towns";
    private static readonly List<string> Problems = new();
    private static readonly FieldInfo TownsField = AccessTools.Field(typeof(Dialog_Diplomacy), "towns");
    private static readonly FieldInfo LiveMessages = AccessTools.Field(typeof(Messages), "liveMessages");
    private static readonly MethodInfo ImageMethod = AccessTools.Method(typeof(Widgets), nameof(Widgets.ButtonImage),
        new[] { typeof(Rect), typeof(Texture2D), typeof(Color), typeof(Color), typeof(bool), typeof(string) });
    private static readonly MethodInfo ScrollMethod = AccessTools.Method(typeof(Widgets), nameof(Widgets.BeginScrollView),
        new[] { typeof(Rect), typeof(Vector2).MakeByRefType(), typeof(Rect), typeof(bool) });

    [HarmonyPatch(typeof(CommsHubChecks), nameof(Register))]
    private static class RegisterChecks
    {
        private static void Postfix(bool __runOriginal)
        {
            if (!__runOriginal || AutoTest.Plan != TownsPlan) return;
            AutoTest.AfterReload.Add(Check);
            AutoTest.Checks.Add(() => Problems);
        }
    }

    private static void Witness(string evidence) => Log.Message($"[LivingWorld:test] {TownsPlan} {evidence}");

    private static void Check()
    {
        var cases = new (string Name, Action Check)[]
        {
            ("T1 gate: radio desk has Towns", CheckGateRadio),
            ("T1 gate: no Towns on the Chronicle desk", CheckGateChronicle),
            ("T1 gate: no Towns on a town-gizmo desk", CheckGateGizmo),
            ("T2 list: rows, order, cap", CheckList),
            ("T2b list: no home colony", CheckListNoHome),
            ("T3 pin: toggles one follow", CheckPin),
            ("T4 no side effects", CheckSideEffects),
            ("T5 stale: no live pin", CheckStale),
            ("T6 limit: refused with the existing message", CheckLimit),
            ("T7 end to end: same pin as the town tab", CheckLetter),
            ("T8 empty", CheckEmpty),
        };
        int skipped = 0;
        foreach (var test in cases)
        {
            string result = Run(test.Name, () =>
            {
                try { test.Check(); }
                catch (Exception e) when (e is not InvalidOperationException)
                {
                    throw new InvalidOperationException($"{e.GetType().Name}: {e.Message} {e.StackTrace}");
                }
            }, TownsPlan);
            if (result == null) continue;
            Problems.Add(result);
            if (result.Contains(": SKIP ", StringComparison.Ordinal)) skipped++;
        }
        Witness($"required={cases.Length} executed={cases.Length - skipped} skipped={skipped}");
    }

    // ---- helpers ------------------------------------------------------------------------------------------------

    private static TownsGui Open(DealingsFixture fixture, out Dialog_Diplomacy desk)
    {
        desk = fixture.OpenDesk();
        var gui = new TownsGui(desk);
        gui.Paint();
        Expect(gui.Buttons.TryGetValue(TownsLabel, out var button) && button.Active, "missing enabled Towns control");
        gui.Click(TownsLabel);
        Expect(TownsField.GetValue(desk) != null, "clicking Towns built no snapshot");
        return gui;
    }

    private static List<Settlement> ActiveSurfaceTowns(Faction faction)
    {
        PlanetLayer layer = Territory.LayerOf(PlayerDiplomacy.DeskHome().Parent.Tile);
        return Find.WorldObjects.Settlements.Where(s => s.Faction == faction && s.Spawned && !s.Destroyed
            && s.GetComponent<CompSettlementLife>() is { Active: true } && Territory.LayerOf(s.Tile) == layer).ToList();
    }

    private static string RowText(Settlement town, Map home) =>
        $"{town.LabelCap} · {Mathf.RoundToInt(Find.WorldGrid.ApproxDistanceInTiles(home.Parent.Tile, town.Tile))} tiles";

    private static FactionState StateOf(Faction faction) =>
        LivingWorldComponent.Instance.ExistingStateFor(faction) ?? throw new InvalidOperationException("SKIP no faction state");

    private static void NeedTown(TownsGui gui) =>
        Expect(gui.Pins.Count > 0, "no row pin was drawn (the view lists no towns)");

    // ---- cases --------------------------------------------------------------------------------------------------

    private static void CheckGateRadio()
    {
        using var fixture = new DealingsFixture();
        fixture.SetUp();
        var desk = fixture.OpenDesk();
        using var gui = new TownsGui(desk);
        gui.Paint();
        Expect(gui.Labels.Contains("LW_Dipl_Title".Translate(fixture.Faction.Name).Resolve()), "radio desk did not repaint");
        Expect(gui.Buttons.TryGetValue(TownsLabel, out var towns) && towns.Active, "no enabled Towns button on the radio desk");
        Expect(gui.Buttons.ContainsKey(ActionLabel), "Recent dealings button missing beside Towns");
    }

    private static void CheckGateChronicle()
    {
        using var fixture = new DealingsFixture();
        fixture.SetUp();
        var desk = new Dialog_Diplomacy(fixture.Faction);
        Find.WindowStack.Add(desk);
        try
        {
            using var gui = new TownsGui(desk);
            gui.Paint();
            Expect(gui.Labels.Contains("LW_Dipl_Title".Translate(fixture.Faction.Name).Resolve()), "Chronicle desk did not repaint");
            Expect(!gui.Buttons.ContainsKey(TownsLabel), "Towns button drawn on the Chronicle-button desk");
        }
        finally { desk.Close(doCloseSound: false); }
    }

    private static void CheckGateGizmo()
    {
        using var fixture = new DealingsFixture();
        fixture.SetUp();
        Settlement town = ActiveSurfaceTowns(fixture.Faction).FirstOrDefault(t => t.GetComponent<CompSettlementLife>().CanOpenTownDiplomacy)
            ?? throw new InvalidOperationException("SKIP no town of the faction opens town diplomacy");
        var desk = new Dialog_Diplomacy(town);
        Find.WindowStack.Add(desk);
        try
        {
            using var gui = new TownsGui(desk);
            gui.Paint();
            Expect(gui.Labels.Contains("LW_Dipl_Title".Translate(fixture.Faction.Name).Resolve()), "town desk did not repaint");
            Expect(!gui.Buttons.ContainsKey(TownsLabel), "Towns button drawn on a town-gizmo desk");
        }
        finally { desk.Close(doCloseSound: false); }
    }

    private static void CheckList()
    {
        using var fixture = new DealingsFixture();
        fixture.SetUp();
        Faction faction = fixture.Faction;
        Map home = PlayerDiplomacy.DeskHome();
        var expected = ActiveSurfaceTowns(faction);
        Expect(expected.Count > 0, "SKIP the faction has no active Surface town");
        using var gui = Open(fixture, out var desk);
        var rows = Dialog_Diplomacy.BuildTownRows(faction, StateOf(faction), home, out int hidden);
        Log.Message($"[LivingWorld:census] desk towns={rows.Count}");
        Expect(hidden == 0 && rows.Count == expected.Count && rows.Select(r => r.Id).OrderBy(i => i).SequenceEqual(expected.Select(t => t.ID).OrderBy(i => i)),
            $"rows {rows.Count} (hidden {hidden}) differ from the independent count {expected.Count}");
        if (rows.Count < 2) Witness("list order not exercised (rows<2)");
        for (int i = 1; i < rows.Count; i++)
            Expect(rows[i - 1].Distance < rows[i].Distance || (rows[i - 1].Distance == rows[i].Distance && rows[i - 1].Id < rows[i].Id),
                "rows are not ordered by distance then id");
        var drawn = rows.Select(r => RowText(r.Town, home)).ToList();
        Expect(gui.Labels.Where(l => l.EndsWith(" tiles", StringComparison.Ordinal)).SequenceEqual(drawn), "drawn rows differ from the snapshot rows");
        Expect(gui.Labels.Contains($"Surface towns {faction.Name} owned when you opened this view, nearest to {home.Parent.Label} first. "
            + "Distances are straight-line estimates in world tiles, not travel routes."), "scope text missing or different");
        Expect(gui.Labels.Contains("Pin a town to get its news in a letter of its own, if letters are switched on. Pinned towns are listed on the Region page."),
            "pinning text missing or different");

        // A town's name opens its story; the desk stays as it was.
        NeedTown(gui);
        gui.ClickAt(new Vector2(10f, gui.Pins[0].y));
        Expect(Find.WindowStack.WindowOfType<Dialog_TownStory>()?.Tile == rows[0].Town.Tile, "the first town's name did not open its story");
        Find.WindowStack.TryRemove(typeof(Dialog_TownStory), doCloseSound: false);
        gui.Paint();

        // Over the cap: the same towns listed again, in the unsaved list only.
        var list = StateOf(faction).settlements;
        var saved = list.ToList();
        try
        {
            while (list.Count < 35) list.Add(saved[list.Count % saved.Count]);
            var capped = Dialog_Diplomacy.BuildTownRows(faction, StateOf(faction), home, out int more);
            Expect(capped.Count == 30 && more == 5, $"cap gave {capped.Count} rows and {more} hidden, wanted 30 and 5");
            gui.Click("Back to Regional desk");
            gui.Click(TownsLabel);
            Expect(gui.Labels.Contains("5 farther towns are not shown."), "cap line missing");
            Expect(gui.Labels.Count(l => l.EndsWith(" tiles", StringComparison.Ordinal)) == 30, "capped view did not list 30 rows");
        }
        finally { list.Clear(); list.AddRange(saved); }
        Witness($"list rows={rows.Count} independent={expected.Count} capped=30+5");
    }

    private static void CheckListNoHome()
    {
        using var fixture = new DealingsFixture();
        fixture.SetUp();
        Faction faction = fixture.Faction;
        var expected = ActiveSurfaceTowns(faction);
        Expect(expected.Count > 0, "SKIP the faction has no active Surface town");
        var rows = Dialog_Diplomacy.BuildTownRows(faction, StateOf(faction), null, out int hidden);
        Expect(hidden == 0 && rows.Count == expected.Count && rows.Select(r => r.Id).OrderBy(i => i).SequenceEqual(expected.Select(t => t.ID).OrderBy(i => i)),
            $"no-home rows {rows.Count} (hidden {hidden}) differ from the independent count {expected.Count}");
        Expect(rows.All(r => r.Distance == null), "a no-home row has a distance");
        if (rows.Count < 2) Witness("list-nohome order not exercised (rows<2)");
        for (int i = 1; i < rows.Count; i++)
        {
            int name = StringComparer.Ordinal.Compare(rows[i - 1].Label, rows[i].Label);
            Expect(name < 0 || (name == 0 && rows[i - 1].Id < rows[i].Id), "no-home rows are not ordered by name then id");
        }
        // The scope text the view picks for a snapshot without a home label.
        Expect("LW_Towns_ScopeNoHome".Translate(faction.Name.Named("FACTION"), "".Named("HOME")).Resolve().Contains("No distances"), "no-home scope text not chosen");
        Expect("LW_Towns_CapNoHome".Translate(5.Named("COUNT")).Resolve() == "5 more towns are not shown.", "no-home cap text missing or different");
        Witness($"list-nohome rows={rows.Count}");
    }

    private static void CheckPin()
    {
        using var fixture = new DealingsFixture();
        fixture.SetUp();
        using var gui = Open(fixture, out var desk);
        NeedTown(gui);
        var row = Rows(desk)[0];
        int before = Follows.Revision, count = LivingWorldComponent.Instance.followed.Count;
        Expect(!Follows.Is(FollowKind.Town, row.Id), "SKIP the first town is already pinned");
        try
        {
            gui.ClickPin(0);
            var keys = LivingWorldComponent.Instance.followed;
            Expect(keys.Count == count + 1 && Follows.Is(FollowKind.Town, row.Id) && Follows.Revision == before + 1,
                $"first click: pins {keys.Count - count}, revision +{Follows.Revision - before}");
            var key = keys.Single(k => k.kind == FollowKind.Town && k.id == row.Id);
            Expect(key.label == row.Label, $"pin label '{key.label}' differs from '{row.Label}'");
            var page = new Page_Region();
            page.OnOpen();
            page.Refresh(LivingWorldComponent.Instance.chronicle, Find.TickManager.TicksGame, Time.realtimeSinceStartup);
            Expect(page.followRows.Any(r => r.key.kind == FollowKind.Town && r.key.id == row.Id), "the Region page did not list the pinned town");
            gui.ClickPin(0);
            Expect(keys.Count == count && !Follows.Is(FollowKind.Town, row.Id) && Follows.Revision == before + 2, "second click did not unpin");
            page.Refresh(LivingWorldComponent.Instance.chronicle, Find.TickManager.TicksGame, Time.realtimeSinceStartup + 1f);
            Expect(!page.followRows.Any(r => r.key.kind == FollowKind.Town && r.key.id == row.Id), "the Region page kept the unpinned town");
        }
        finally
        {
            Unpin(row.Id);
            Follows.Revision = before;
        }
    }

    private static void Unpin(int id)
    {
        if (Follows.Is(FollowKind.Town, id)) Follows.Toggle(FollowKind.Town, id, "");
    }

    private static List<Dialog_Diplomacy.TownRow> Rows(Dialog_Diplomacy desk)
    {
        object snapshot = TownsField.GetValue(desk);
        return ((IEnumerable<Dialog_Diplomacy.TownRow>)snapshot.GetType().GetProperty("Rows").GetValue(snapshot)).ToList();
    }

    private static void CheckSideEffects()
    {
        using var fixture = new DealingsFixture();
        fixture.SetUp();
        var player = Faction.OfPlayer;
        var outward = fixture.Faction.RelationWith(player);
        var inward = player.RelationWith(fixture.Faction);
        int envoys = WorldParty.All.Count();
        var desk = fixture.OpenDesk();
        using var gui = new TownsGui(desk);
        gui.Paint();
        object before = fixture.Stamp(outward, inward);
        gui.Click(TownsLabel);
        NeedTown(gui);
        gui.Paint();
        Expect(Equals(before, fixture.Stamp(outward, inward)), "browsing changed Chronicle, letters, goodwill, Rand or ids");
        int id = Rows(desk)[0].Id, revision = Follows.Revision;
        try
        {
            gui.ClickPin(0);
            gui.ClickPin(0);
            Expect(Follows.Revision == revision + 2, "the two pin clicks did not toggle twice");
            Follows.Revision = revision;
            Expect(Equals(before, fixture.Stamp(outward, inward)), "pinning changed Chronicle, letters, goodwill, Rand or ids");
            Expect(WorldParty.All.Count() == envoys, "the envoy list changed");
        }
        finally
        {
            Unpin(id);
            Follows.Revision = revision;
        }
    }

    private static void CheckStale()
    {
        using var fixture = new DealingsFixture();
        fixture.SetUp();
        Faction faction = fixture.Faction;
        var stack = Find.WindowStack;
        using var gui = Open(fixture, out var desk);
        NeedTown(gui);
        var row = Rows(desk)[0];
        object snapshot = TownsField.GetValue(desk);
        int pins = gui.Pins.Count;
        var oldPinPoint = gui.Pins[0];
        Expect(pins > 0, "no live pin before the town changed hands");
        Faction other = Find.FactionManager.AllFactionsListForReading.FirstOrDefault(f => f != faction && !f.IsPlayer && f.def.humanlikeFaction)
            ?? throw new InvalidOperationException("SKIP no second faction");
        var factionField = AccessTools.Field(typeof(WorldObject), "factionInt");
        try
        {
            factionField.SetValue(row.Town, other);
            gui.Paint();
            Expect(gui.Pins.Count == pins - 1, $"the pin of a town that changed hands was drawn ({gui.Pins.Count} of {pins})");
            gui.ClickAt(oldPinPoint);
            Expect(!Follows.Is(FollowKind.Town, row.Id), "a click on the pin of a town that changed hands changed the follow list");
            gui.Click("Back to Regional desk"); // navigation only, back to the desk for the next sub-check
        }
        finally { factionField.SetValue(row.Town, faction); }

        // A replayed snapshot: the window was closed and reopened, so it belongs to an earlier opening.
        gui.Paint();
        gui.Click(TownsLabel);
        snapshot = TownsField.GetValue(desk);
        gui.Paint();
        var oldPin = gui.Pins[0];
        desk.Close(doCloseSound: false);
        stack.Add(desk);
        Expect(TownsField.GetValue(desk) == null, "reopening kept the snapshot");
        TownsField.SetValue(desk, snapshot);
        gui.Paint();
        Expect(gui.Pins.Count == 0, "a replayed snapshot drew a live pin");
        gui.ClickAt(oldPin);
        Expect(!Follows.Is(FollowKind.Town, row.Id), "a replayed click changed the follow list");

        // The removal revision moved: the desk closes, and a replay after reopening does nothing.
        TownsField.SetValue(desk, null);
        gui.Paint();
        gui.Click(TownsLabel);
        snapshot = TownsField.GetValue(desk);
        var mod = typeof(LivingWorldMod);
        var revision = AccessTools.Property(mod, nameof(LivingWorldMod.RemovalRevision));
        int removal = LivingWorldMod.RemovalRevision;
        try
        {
            revision.SetValue(null, removal + 1);
            gui.Paint();
            Expect(!stack.IsOpen(desk) && gui.Pins.Count == 0, "the desk stayed open after the removal revision moved");
            stack.Add(desk);
            TownsField.SetValue(desk, snapshot);
            gui.Paint();
            Expect(gui.Pins.Count == 0 && !Follows.Is(FollowKind.Town, row.Id), "a replay after the revision bump drew a pin");
        }
        finally { revision.SetValue(null, removal); }

        // A second desk has a snapshot of its own.
        desk.Close(doCloseSound: false);
        var first = fixture.OpenDesk();
        using (var firstGui = new TownsGui(first))
        {
            firstGui.Paint();
            firstGui.Click(TownsLabel);
            var second = new Dialog_Diplomacy(faction, () => true);
            stack.Add(second);
            try { Expect(TownsField.GetValue(first) != null && TownsField.GetValue(second) == null, "two desks share a Towns snapshot"); }
            finally { second.Close(doCloseSound: false); }
        }
        Witness("stale: changed hands, replay after close, removal revision bump, second desk; world swap is covered by LiveContext, not replayed");
    }

    private static void CheckLimit()
    {
        using var fixture = new DealingsFixture();
        fixture.SetUp();
        using var gui = Open(fixture, out var desk);
        NeedTown(gui);
        var row = Rows(desk)[0];
        var keys = LivingWorldComponent.Instance.followed;
        var saved = keys.ToList();
        int max = Tuning.T.followMax, before = Follows.Revision;
        string message = "LW_FollowMax".Translate(max).Resolve();
        var live = (IList<Message>)LiveMessages.GetValue(null);
        try
        {
            keys.Clear();
            for (int i = 0; i < max; i++) keys.Add(new FollowKey { kind = FollowKind.Figure, id = -1000 - i, label = "filler" });
            live.Where(m => m.text == message).ToList().ForEach(m => live.Remove(m));
            gui.ClickPin(0);
            Expect(keys.Count == max && !Follows.Is(FollowKind.Town, row.Id) && Follows.Revision == before, "the click at the limit changed the list");
            Expect(live.Any(m => m.text == message), "the existing limit message did not show");
        }
        finally
        {
            keys.Clear();
            keys.AddRange(saved);
            Follows.Revision = before;
            live.Where(m => m.text == message).ToList().ForEach(m => live.Remove(m));
        }
    }

    private static void CheckLetter()
    {
        using var fixture = new DealingsFixture();
        fixture.SetUp();
        var comp = LivingWorldComponent.Instance;
        using var gui = Open(fixture, out var desk);
        NeedTown(gui);
        var row = Rows(desk)[0];
        ChronicleLog live = comp.chronicle;
        var log = new ChronicleLog { followScannedId = live.followScannedId, followDay = GenDate.DaysPassed, followLettersToday = 0 };
        int nextId = comp.IdHighWater, revision = Follows.Revision;
        var policy = LivingWorldMod.Stored.letterPolicy;
        var letters = Find.LetterStack.LettersListForReading.ToList();
        string text = "comms-towns plundered " + row.Id;
        try
        {
            LivingWorldMod.Stored.letterPolicy = LetterPolicy.Digest;
            comp.chronicle = log;
            gui.ClickPin(0);
            Expect(Follows.Is(FollowKind.Town, row.Id), "the desk pin did not follow the town");
            var def = DefDatabase<ChronicleEventDef>.GetNamed("LW_SettlementPlundered");
            var entry = log.Record(def, text, row.Town.Faction, null, row.Town);
            log.FollowTick();
            string label = "LW_FollowLetterLabel".Translate(row.Label).Resolve();
            var own = Find.LetterStack.LettersListForReading.Except(letters).Where(l => l.Label.Resolve() == label).ToList();
            Expect(entry != null && own.Count == 1, $"{own.Count} letters labelled '{label}' for entry {entry?.id}");
        }
        finally
        {
            comp.chronicle = live;
            LivingWorldMod.Stored.letterPolicy = policy;
            foreach (Letter l in Find.LetterStack.LettersListForReading.Except(letters).ToList()) Find.LetterStack.RemoveLetter(l);
            AccessTools.Field(typeof(LivingWorldComponent), "nextId").SetValue(comp, nextId);
            Unpin(row.Id);
            Follows.Revision = revision;
        }
    }

    private static void CheckEmpty()
    {
        using var fixture = new DealingsFixture();
        fixture.SetUp();
        Faction faction = fixture.Faction;
        var state = StateOf(faction);
        var list = state.settlements;
        var saved = list.ToList();
        try
        {
            // The stock radio desk closes without a town of the faction, so this desk takes its context from the check.
            var desk = new Dialog_Diplomacy(faction, () => true);
            Find.WindowStack.Add(desk);
            using var gui = new TownsGui(desk);
            gui.Paint();
            list.Clear();
            var rows = Dialog_Diplomacy.BuildTownRows(faction, state, PlayerDiplomacy.DeskHome(), out int hidden);
            Expect(rows.Count == 0 && hidden == 0, "a faction with no active Surface town still had rows");
            Expect(Dialog_Diplomacy.BuildTownRows(faction, null, PlayerDiplomacy.DeskHome(), out _).Count == 0, "no state still had rows");
            gui.Click(TownsLabel);
            Expect(gui.Labels.Contains($"No Surface towns of {faction.Name} were found when this view opened."), $"empty text missing in [{string.Join(" | ", gui.Labels)}]");
            Expect(gui.Pins.Count == 0, "an empty view drew a pin");
        }
        finally
        {
            list.Clear();
            list.AddRange(saved);
            Find.WindowStack.WindowOfType<Dialog_Diplomacy>()?.Close(doCloseSound: false);
        }
    }

    /// <summary>Paints and clicks a desk headless (as DeskGui does) and also sees the row pins: the image buttons after the close X.</summary>
    internal sealed class TownsGui : IDisposable
    {
        internal readonly Dictionary<string, (Rect Rect, bool Active)> Buttons = new();
        internal readonly List<string> Labels = new();
        internal readonly List<Vector2> Pins = new();
        private static TownsGui observing;
        private readonly Harmony hook = new("urekd.livingworld.test.towns.gui");
        private readonly Dialog_Diplomacy desk;
        private readonly Rect body;
        private static readonly MethodInfo LinkMethod = AccessTools.Method(typeof(TownLink), nameof(TownLink.Over));
        private Vector2 origin, pointer;
        private Rect view;
        private int images;

        internal TownsGui(Dialog_Diplomacy desk)
        {
            this.desk = desk;
            body = new Rect(Vector2.zero, desk.InitialSize).ContractedBy(Window.StandardMargin).AtZero();
            hook.Patch(ButtonMethod, postfix: new HarmonyMethod(typeof(TownsGui), nameof(Button)));
            hook.Patch(LabelMethod, postfix: new HarmonyMethod(typeof(TownsGui), nameof(Label)));
            hook.Patch(ImageMethod, postfix: new HarmonyMethod(typeof(TownsGui), nameof(Image)));
            hook.Patch(ScrollMethod, prefix: new HarmonyMethod(typeof(TownsGui), nameof(Scroll)));
            hook.Patch(LinkMethod, prefix: new HarmonyMethod(typeof(TownsGui), nameof(Link)));
        }

        private static bool Painting => observing != null && Event.current?.type == EventType.Repaint;
        private static void Button(Rect rect, string label, bool active) { if (Painting) observing.Buttons[label] = (rect, active); }
        private static void Label(string label) { if (Painting) observing.Labels.Add(label); }
        private static void Scroll(Rect outRect)
        {
            if (observing != null) observing.view = outRect;
            if (Painting) observing.origin = outRect.position;
        }

        /// <summary>The game clips clicks to the scrolled area; without a screen a row far down the list would take the click on the button below it.</summary>
        private static bool Link() => observing == null || Event.current?.type == EventType.Repaint || observing.view.Contains(observing.pointer);

        private static void Image(Rect butRect)
        {
            // The first image is the close X (before the scroll view); the rest are row pins, inside it.
            if (Painting && observing.images++ > 0) observing.Pins.Add(observing.origin + butRect.center);
        }

        internal void Paint()
        {
            Buttons.Clear();
            Labels.Clear();
            Pins.Clear();
            images = 0;
            origin = Vector2.zero;
            Draw(EventType.Repaint, new Vector2(-1f, -1f));
        }

        internal void Click(string label)
        {
            Expect(Buttons.TryGetValue(label, out var button), "cannot click missing control " + label);
            ClickAt(button.Rect.center);
        }

        internal void ClickPin(int index)
        {
            Expect(index < Pins.Count, "cannot click missing pin " + index);
            ClickAt(Pins[index]);
        }

        internal void ClickAt(Vector2 point)
        {
            Draw(EventType.MouseDown, point);
            Draw(EventType.MouseUp, point);
            Paint();
        }

        private void Draw(EventType type, Vector2 point)
        {
            var stack = Find.WindowStack;
            var saved = (Event.current, stack.currentlyDrawnWindow, desk.windowRect);
            observing = this;
            pointer = point;
            try
            {
                Event.current = new Event { type = type, mousePosition = point, button = 0 };
                stack.currentlyDrawnWindow = desk;
                desk.windowRect = new Rect(Vector2.zero, desk.InitialSize);
                desk.DoWindowContents(body);
            }
            finally
            {
                observing = null;
                (Event.current, stack.currentlyDrawnWindow, desk.windowRect) = saved;
            }
        }

        public void Dispose()
        {
            hook.Unpatch(ButtonMethod, HarmonyPatchType.Postfix, hook.Id);
            hook.Unpatch(LabelMethod, HarmonyPatchType.Postfix, hook.Id);
            hook.Unpatch(ImageMethod, HarmonyPatchType.Postfix, hook.Id);
            hook.Unpatch(ScrollMethod, HarmonyPatchType.Prefix, hook.Id);
            hook.Unpatch(LinkMethod, HarmonyPatchType.Prefix, hook.Id);
        }
    }
}
