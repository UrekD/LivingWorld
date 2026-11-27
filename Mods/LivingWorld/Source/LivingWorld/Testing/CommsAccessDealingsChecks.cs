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
using static LivingWorld.Testing.CommsHubChecks;

namespace LivingWorld.Testing;

internal static class CommsAccessDealingsChecks
{
    internal const string DealingsPlan = "comms-access-dealings";
    internal const string ActionLabel = "Recent dealings";
    internal const string BackLabel = "Back to Regional desk";
    internal static readonly MethodInfo ButtonMethod = AccessTools.Method(typeof(Widgets), nameof(Widgets.ButtonText),
        new[] { typeof(Rect), typeof(string), typeof(bool), typeof(bool), typeof(bool), typeof(TextAnchor?) });
    internal static readonly MethodInfo LabelMethod = AccessTools.Method(typeof(Widgets), nameof(Widgets.Label),
        new[] { typeof(Rect), typeof(string) });
    private static readonly MethodInfo Notify = AccessTools.Method(typeof(IdeoUtility), nameof(IdeoUtility.Notify_HistoryEvent),
        new[] { typeof(HistoryEvent), typeof(bool) });
    private static readonly List<string> Problems = new();
    private static readonly FieldInfo FactionEvents = AccessTools.Field(typeof(HistoryEventsManager), "eventsAffectingFaction");
    private static readonly FieldInfo Relations = AccessTools.Field(typeof(Faction), "relations");
    private static readonly MethodInfo SaveGame = AccessTools.Method(typeof(GameDataSaveLoader), nameof(GameDataSaveLoader.SaveGame));
    private static readonly Harmony ReloadHook = new("urekd.livingworld.test.dealings.reload");
    private static readonly FieldInfo Dealings = AccessTools.Field(typeof(Dialog_Diplomacy), "dealings");
    private static (Dialog_Diplomacy Desk, Game Game, object Details) previous;

    [HarmonyPatch(typeof(CommsHubChecks), nameof(Register))]
    private static class RegisterChecks
    {
        private static void Postfix(bool __runOriginal)
        {
            if (!__runOriginal || AutoTest.Plan != DealingsPlan) return;
            AutoTest.BeforeSave.Add(() => ReloadHook.Patch(SaveGame,
                postfix: new HarmonyMethod(typeof(CommsAccessDealingsChecks), nameof(KeepDeskAcrossReload))));
            AutoTest.AfterReload.Add(Check);
            AutoTest.Checks.Add(() => Problems);
        }
    }

    private static void Check()
    {
        var cases = new (string Name, Action Check)[]
        {
            ("live radio action", CheckAction),
            ("exact records, cutoff and order", CheckProjection),
            ("overflow and damaged records", CheckDamage),
            ("standing and simulation state", CheckStanding),
            ("desk provenance and covered input", CheckProvenance),
            ("source expiry and reopen", CheckExpiry),
            ("save/reload expiry", CheckReload)
        };
        int skipped = 0;
        foreach (var test in cases)
        {
            string result = Run(test.Name, test.Check, DealingsPlan);
            if (result == null) continue;
            Problems.Add(result);
            if (result.Contains(": SKIP ", StringComparison.Ordinal)) skipped++;
        }
        Witness($"required={cases.Length} executed={cases.Length - skipped} skipped={skipped}");
    }

    internal static void Witness(string evidence) => Log.Message($"[LivingWorld:test] {DealingsPlan} {evidence}");

    private static void CheckAction()
    {
        using var fixture = new DealingsFixture();
        fixture.SetUp();
        var desk = fixture.OpenDesk();
        using var gui = new DeskGui(desk);
        gui.Paint();
        Expect(gui.Labels.Contains("LW_Dipl_Title".Translate(fixture.Faction.Name).Resolve()), "exact desk title did not repaint");
        Witness("exact radio desk repainted; entering enabled Recent dealings assertion");
        Expect(gui.Buttons.TryGetValue(ActionLabel, out var action) && action.Active, "missing enabled Recent dealings control");
        CheckWrappedTitle(gui, desk, fixture.Faction);
        gui.Click(ActionLabel);
        Expect(gui.Buttons.ContainsKey(BackLabel), "opening Recent dealings did not paint Back");
    }

    private static void CheckWrappedTitle(DeskGui gui, Dialog_Diplomacy desk, Faction faction)
    {
        string name = faction.HasName ? faction.Name : null;
        string intro = Field<string>(desk, "intro") ?? Field<string>(desk, "cannot");
        try
        {
            faction.Name = "The Confederation of the Northern Settlements and the Eastern Highlands";
            gui.Paint();
            string title = "LW_Dipl_Title".Translate(faction.Name);
            Expect(gui.LabelRects.TryGetValue(title, out Rect titleRect), "long title did not repaint");
            Text.Font = GameFont.Medium;
            float height = Text.CalcHeight(title, titleRect.width);
            Expect(height > 34f && titleRect.height >= height, "long title did not receive enough height");
            Expect(intro != null && gui.LabelRects.TryGetValue(intro, out Rect introRect) && introRect.yMin > titleRect.yMax,
                "desk body overlapped the wrapped title");
        }
        finally
        {
            faction.Name = name;
            gui.Paint();
        }
    }

    private static void CheckProjection()
    {
        using var fixture = new DealingsFixture();
        fixture.SetUp();
        Faction other = Find.FactionManager.AllFactionsListForReading.FirstOrDefault(f => f != fixture.Faction && !f.IsPlayer)
            ?? throw new InvalidOperationException("SKIP no distinct non-player faction");
        int now = fixture.Now, day = fixture.Today;
        HistoryEventDef positive = fixture.Positive, negative = fixture.Negative;
        fixture.ResetHistory();
        fixture.Seed(() =>
        {
            fixture.Record(positive, now - 60 * day - 1, 92, fixture.Faction);
            fixture.Record(positive, now - 60 * day, 91, fixture.Faction);
            fixture.Record(positive, now - 2 * day, 24, fixture.Faction);
            fixture.Record(negative, now - day, -11, other);
            fixture.Record(negative, now - day, -12, null);
        });
        var ticks = new List<int>();
        var amounts = new List<int>();
        fixture.Manager.GetRecent(negative, 60 * day, ticks, amounts);
        Expect(ticks.SequenceEqual(new[] { now - day }) && amounts.SequenceEqual(new[] { -12 }),
            "unscoped colonist record did not exist in native null-faction query");

        var desk = fixture.OpenDesk();
        using var gui = new DeskGui(desk);
        OpenDetails(gui);
        Rows(gui, fixture.Row(positive, now - 2 * day, 24), fixture.Row(positive, now - 60 * day, 91));
        gui.Click(BackLabel);
        fixture.Seed(() =>
        {
            fixture.Record(positive, now - day, 25, fixture.Faction);
            fixture.Record(positive, now - day, 26, fixture.Faction);
            fixture.Record(positive, now, 0, fixture.Faction);
            fixture.Record(positive, now + 1, 99, fixture.Faction);
            fixture.Record(negative, now - 4 * day, -27, fixture.Faction);
            fixture.Record(negative, now - 3 * day, -28, fixture.Faction);
            fixture.Record(negative, now - 2 * day, -29, fixture.Faction);
            fixture.Record(negative, now - day, -30, fixture.Faction);
            fixture.Record(negative, now - day, -31, fixture.Faction);
            fixture.Record(negative, now - day, -31, fixture.Faction);
            fixture.Record(negative, now, -32, fixture.Faction);
        });
        OpenDetails(gui);
        Rows(gui, fixture.Row(negative, now, -32), fixture.Row(positive, now - day, 26),
            fixture.Row(positive, now - day, 25), fixture.Row(negative, now - day, -31),
            fixture.Row(negative, now - day, -31), fixture.Row(negative, now - day, -30),
            fixture.Row(positive, now - 2 * day, 24), fixture.Row(negative, now - 2 * day, -29));
        Expect(gui.Labels.Contains(Scope), "scope or recorded-amount explanation did not repaint");
        Witness("projection displayed 8 rows from 11 qualifying records; exact cutoff, repeated rows, signed values and scope verified");
    }

    internal const string Scope = "Up to 8 recorded adjustments from the last 60 days. Amounts can differ from changes in standing. Some dealings may be missing from the record.";
    private const string Quiet = "No recorded adjustments in the last 60 days.";
    private const string Unavailable = "Recent dealings are unavailable.";

    private static void OpenDetails(DeskGui gui)
    {
        gui.Paint();
        Expect(gui.Buttons.TryGetValue(ActionLabel, out var button) && button.Active, "missing enabled Recent dealings control");
        gui.Click(ActionLabel);
        Expect(gui.Buttons.TryGetValue(BackLabel, out var back) && back.Active, "opening Recent dealings did not paint enabled Back");
    }

    private static void Rows(DeskGui gui, params string[] expected)
    {
        string[] drawn = gui.Labels.Where(l => l.Contains(" · Recorded adjustment ", StringComparison.Ordinal)).ToArray();
        Expect(drawn.SequenceEqual(expected), $"dated rows differ: [{string.Join(" | ", drawn)}] wanted [{string.Join(" | ", expected)}]");
    }

    private static void CheckDamage()
    {
        using var fixture = new DealingsFixture();
        fixture.SetUp();
        fixture.ResetHistory();
        HistoryEventDef overflow = fixture.Positive;
        int max = overflow.maxRemembered;
        fixture.Seed(() =>
        {
            overflow.maxRemembered = 2;
            try
            {
                fixture.Record(overflow, fixture.Now - 3 * fixture.Today, 83, fixture.Faction);
                fixture.Record(overflow, fixture.Now - 2 * fixture.Today, -54, fixture.Faction);
                fixture.Record(overflow, fixture.Now - fixture.Today, 17, fixture.Faction);
            }
            finally { overflow.maxRemembered = max; }
            fixture.Record(fixture.Negative, fixture.Now, -9, fixture.Faction);
        });
        var corrupt = fixture.RecordLists(overflow);
        Expect(corrupt.Ticks.SequenceEqual(new[] { fixture.Now - 2 * fixture.Today, fixture.Now - fixture.Today })
            && corrupt.Amounts.SequenceEqual(new[] { 83, -54, 17 }), "stock overflow did not leave the known backing-list mismatch");
        Witness($"native overflow ticks={corrupt.Ticks.Count} amounts={corrupt.Amounts.Count}");
        Expect(!Dialog_Diplomacy.ReadDealings(fixture.Manager, fixture.Faction, fixture.Now, rows: null, out int matches)
            && matches == 1, "availability counted mispaired native records or missed the valid pair");
        var desk = fixture.OpenDesk();
        using var gui = new DeskGui(desk);
        OpenDetails(gui);
        Rows(gui, fixture.Row(fixture.Negative, fixture.Now, -9));
        Expect(gui.Labels.Contains(Scope) && !gui.Labels.Contains(Unavailable), "verified rows lost the scope note");
        fixture.SetManagerAvailable(false);
        gui.Paint();
        Rows(gui, fixture.Row(fixture.Negative, fixture.Now, -9));
        fixture.SetManagerAvailable(true);
        gui.Click(BackLabel);
        var good = fixture.RecordLists(fixture.Negative);
        good.Ticks.Clear();
        good.Amounts.Clear();

        void CheckUnavailable()
        {
            OpenDetails(gui);
            Rows(gui);
            Expect(gui.Labels.Contains(Unavailable) && !gui.Labels.Contains(Quiet), "unreadable source was presented as quiet");
            gui.Click(BackLabel);
        }

        CheckUnavailable();
        corrupt.Amounts.Clear();
        CheckUnavailable();
        fixture.SetAmounts(overflow, null);
        CheckUnavailable();
        fixture.SetAmounts(overflow, new List<int> { int.MinValue, -54 });
        CheckUnavailable();
        corrupt.Ticks[0] = fixture.Now;
        fixture.SetAmounts(overflow, new List<int> { 83, -54 });
        CheckUnavailable();
        ushort index = overflow.index;
        overflow.index = ushort.MaxValue;
        try { CheckUnavailable(); }
        finally { overflow.index = index; }
        corrupt.Ticks[0] = int.MinValue;
        fixture.SetAmounts(overflow, new List<int> { int.MinValue, -54 });
        OpenDetails(gui);
        Rows(gui, fixture.Row(overflow, fixture.Now - fixture.Today, -54));
        gui.Click(BackLabel);
        fixture.SetManagerAvailable(false);
        CheckUnavailable();
        fixture.SetManagerAvailable(true);
        fixture.ResetHistory();
        OpenDetails(gui);
        Rows(gui);
        Expect(gui.Labels.Contains(Quiet), "readable empty history did not paint quiet copy");
        Witness("overflow, short and missing amounts, unpaired sentinel, chronological mismatch, paired sentinel, missing manager and quiet read verified");
    }

    private static void CheckStanding()
    {
        using var fixture = new DealingsFixture();
        fixture.SetUp();
        var desk = fixture.OpenDesk();
        var outward = fixture.Faction.RelationWith(Faction.OfPlayer);
        var inward = Faction.OfPlayer.RelationWith(fixture.Faction);
        outward.baseGoodwill = 52;
        fixture.SetCap(11);
        using var gui = new DeskGui(desk, new Vector2(380f, 225f));
        object Stamp() => fixture.Stamp(outward, inward);
        string relation = outward.kind.GetLabelCap();
        object before = Stamp();
        OpenDetails(gui);
        Expect(gui.Labels.Contains($"Current standing is {relation} (+11)."), "warm standing did not cap base goodwill");
        Rows(gui, fixture.Row(fixture.Negative, fixture.Now - fixture.Today, -9),
            fixture.Row(fixture.Positive, fixture.Now - 2 * fixture.Today, 17));
        gui.Paint();
        gui.ScrollDown();
        Expect(Field<Vector2>(desk, "dealingsScroll").y > 0f, "small details view did not scroll");
        gui.Click(BackLabel);
        Expect(Equals(before, Stamp()) && Find.WindowStack.IsOpen(desk) && gui.Buttons.ContainsKey(ActionLabel),
            "click, repaint, scroll or Back changed simulation state or replaced the desk");

        fixture.SetCap(null);
        before = Stamp();
        OpenDetails(gui);
        Expect(gui.Labels.Contains($"Current relation is {relation}. Current goodwill is unavailable."), "cold cap copy missing");
        gui.Click(BackLabel);
        Expect(Equals(before, Stamp()), "cold cap detail filled cache or changed state");

        var relations = (List<FactionRelation>)Relations.GetValue(fixture.Faction);
        int index = relations.IndexOf(outward);
        Expect(index >= 0, "outward relation missing from fixture");
        relations.RemoveAt(index);
        try
        {
            OpenDetails(gui);
            Expect(gui.Labels.Contains("Current standing is unavailable."), "absent relation did not paint unavailable standing");
            Expect(fixture.Faction.RelationWith(Faction.OfPlayer, allowNull: true) == null, "details generated a relation");
        }
        finally { relations.Insert(index, outward); }
        Witness("warm=1 cold=1 missingRelation=1; relations, history, cache, RNG, gameplay IDs, parties, silver, letters, queues and Chronicle stable");
    }

    private static void CheckProvenance()
    {
        using var fixture = new DealingsFixture();
        fixture.SetUp();
        var stack = Find.WindowStack;
        var factionDesk = new Dialog_Diplomacy(fixture.Faction);
        stack.Add(factionDesk);
        using (var gui = new DeskGui(factionDesk))
        {
            gui.Paint();
            Expect(!gui.Buttons.ContainsKey(ActionLabel), "Factions' desk offered radio details");
        }
        factionDesk.Close(doCloseSound: false);
        Settlement town = Find.WorldObjects.Settlements.FirstOrDefault(t => t.Faction == fixture.Faction && CommandFor(t) != null)
            ?? throw new InvalidOperationException("SKIP no town Diplomacy command for the fixture faction");
        var townDesk = Open(CommandFor(town));
        using (var gui = new DeskGui(townDesk))
        {
            gui.Paint();
            Expect(!gui.Buttons.ContainsKey(ActionLabel), "town desk offered radio details");
        }
        townDesk.Close(doCloseSound: false);

        var state = LivingWorldComponent.Instance.ExistingStateFor(fixture.Faction);
        int original = state.lastPlayerEnvoyTick;
        var radioDesk = fixture.OpenDesk();
        radioDesk.Close(doCloseSound: false);
        state.lastPlayerEnvoyTick = fixture.Now;
        try
        {
            stack.Add(radioDesk);
            Expect(Field<string>(radioDesk, "cannot") != null, "fixture did not block envoy dispatch");
            Field<IList>(radioDesk, "options").Clear();
            fixture.ResetHistory();
            using var gui = new DeskGui(radioDesk);
            gui.Paint();
            var cover = new Dialog_MessageBox("Cover");
            stack.Add(cover);
            try
            {
                Expect(!stack.GetsInput(radioDesk), "fixture dialog did not cover the desk");
                gui.Click(ActionLabel);
                Expect(!gui.Buttons.ContainsKey(BackLabel), "covered desk opened details");
            }
            finally { cover.Close(doCloseSound: false); }
            OpenDetails(gui);
            Expect(gui.Labels.Contains(Quiet), "blocked envoy lost quiet details");
            gui.Click(BackLabel);
            Expect(stack.IsOpen(radioDesk) && gui.Buttons.ContainsKey(ActionLabel), "Back did not return to same desk");
        }
        finally { state.lastPlayerEnvoyTick = original; }
    }

    private static void CheckExpiry()
    {
        using var fixture = new DealingsFixture();
        fixture.SetUp();
        var stack = Find.WindowStack;
        var desk = fixture.OpenDesk();
        using var gui = new DeskGui(desk);
        var power = fixture.Console.GetComp<CompPowerTrader>();
        OpenDetails(gui);
        power.PowerOn = false;
        try
        {
            Expect(!fixture.Console.CanUseCommsNow, "fixture retained radio power");
            gui.Paint();
            Expect(!stack.IsOpen(desk) && gui.Labels.Count == 0, "power loss left details open");
        }
        finally { power.PowerOn = true; }
        stack.Add(desk);
        gui.Paint();
        Expect(gui.Buttons.ContainsKey(ActionLabel) && !gui.Buttons.ContainsKey(BackLabel), "reopened desk retained details");

        OpenDetails(gui);
        fixture.Faction.defeated = true;
        try
        {
            gui.Paint();
            Expect(!stack.IsOpen(desk) && gui.Labels.Count == 0, "invalid faction left details open");
        }
        finally { fixture.Faction.defeated = false; }
        stack.Add(desk);
        OpenDetails(gui);
        var mod = typeof(LivingWorldMod);
        var revision = AccessTools.Property(mod, nameof(LivingWorldMod.RemovalRevision));
        var scope = AccessTools.Inner(mod, "RemovalScope");
        int before = LivingWorldMod.RemovalRevision;
        try
        {
            // Exercise the real revision and preparation guards without discarding live parties or letters.
            using ((IDisposable)Activator.CreateInstance(scope, nonPublic: true))
            {
                gui.Paint();
                Expect(!stack.IsOpen(desk) && gui.Labels.Count == 0, "preparation for removal left details open");
            }
            stack.Add(desk);
            gui.Paint();
            Expect(!stack.IsOpen(desk) && gui.Labels.Count == 0, "pre-removal desk reopened after preparation ended");
        }
        finally { revision.SetValue(null, before); }
    }

    private static void KeepDeskAcrossReload(bool __runOriginal)
    {
        ReloadHook.Unpatch(SaveGame, HarmonyPatchType.Postfix, ReloadHook.Id);
        if (!__runOriginal) return;
        string result = Run("pre-reload details", () =>
        {
            using var fixture = new DealingsFixture();
            fixture.SetUp();
            var desk = fixture.OpenDesk();
            using var gui = new DeskGui(desk);
            OpenDetails(gui);
            Rows(gui, fixture.Row(fixture.Negative, fixture.Now - fixture.Today, -9),
                fixture.Row(fixture.Positive, fixture.Now - 2 * fixture.Today, 17));
            previous = (desk, Current.Game, Dealings.GetValue(desk));
        }, DealingsPlan);
        if (result != null) Problems.Add(result);
    }

    private static void CheckReload()
    {
        var (desk, game, details) = previous;
        previous = default;
        Expect(desk != null && details != null && Current.Game != game, "missing exercised pre-reload details or game did not reload");
        var stack = Find.WindowStack;
        using var gui = new DeskGui(desk);
        // Fixture teardown closed the old window. Restore its in-memory snapshot before any PreOpen.
        Dealings.SetValue(desk, details);
        try
        {
            gui.Paint();
            Rows(gui);
            Expect(!gui.Buttons.ContainsKey(BackLabel) && gui.Labels.Count == 0, "old details repainted in reloaded game");
        }
        finally { Dealings.SetValue(desk, null); }
        Witness("retained pre-reload details drew no stale rows or Back before reopen");
        stack.Add(desk);
        gui.Paint();
        Expect(!stack.IsOpen(desk) && gui.Labels.Count == 0, "old radio desk gained details in reloaded game");
    }

    internal sealed class DealingsFixture : IDisposable
    {
        private RadioFixture radio;
        private History history;
        private HistoryEventsManager originalManager;
        private TickManager clock;
        private Dictionary<Faction, List<GoodwillSituationManager.CachedSituation>> cache;
        private (Faction Target, List<GoodwillSituationManager.CachedSituation> Entry, GoodwillSituationManager.CachedSituation[] Values)[] originalCache;
        private long dateOffset;
        private int originalTick;
        private static readonly FieldInfo GameTick = AccessTools.Field(typeof(TickManager), "ticksGameInt");
        internal HistoryEventsManager Manager { get; private set; }
        internal Faction Faction => radio.Faction;
        internal Pawn Caller => radio.Caller;
        internal Building_CommsConsole Console => radio.Console;
        internal HistoryEventDef Positive { get; private set; }
        internal HistoryEventDef Negative { get; private set; }
        internal int Now { get; private set; }
        internal int Today => GenDate.TicksPerDay;

        internal void SetUp()
        {
            var goodwill = Find.FactionManager?.goodwillSituationManager;
            cache = Field<Dictionary<Faction, List<GoodwillSituationManager.CachedSituation>>>(goodwill, "cachedData");
            if (cache == null) throw new InvalidOperationException("SKIP no native goodwill cache");
            originalCache = cache.Select(e => (e.Key, e.Value, e.Value?.ToArray())).ToArray();
            radio = new RadioFixture();
            radio.SetUp();
            Console.SetFaction(RimWorld.Faction.OfPlayer);
            Expect(Console.Faction == RimWorld.Faction.OfPlayer && Console.GetType() == typeof(Building_CommsConsole)
                && Console.def == ThingDefOf.CommsConsole && Console.CanUseCommsNow, "fixture lacks the powered player stock console");
            if (Faction is not { HasGoodwill: true } || Faction.RelationWith(RimWorld.Faction.OfPlayer, allowNull: true) == null
                || Find.History?.historyEventsManager == null || GameTick?.FieldType != typeof(int))
                throw new InvalidOperationException("SKIP no live goodwill relation, native history or clock");
            (Positive, Negative) = (HistoryEventDefOf.GaveGift, HistoryEventDefOf.MemberCaptured);
            if (Positive is not { maxRemembered: >= 10 } || Negative is not { maxRemembered: >= 10 })
                throw new InvalidOperationException("SKIP missing or incompatible native goodwill event defs");
            history = Find.History;
            originalManager = history.historyEventsManager;
            clock = Find.TickManager;
            originalTick = clock.TicksGame;
            Now = Math.Max(originalTick, 61 * Today);
            var ticks = new List<int>();
            var amounts = new List<int>();
            bool readable = Dialog_Diplomacy.ReadDealings(originalManager, Faction, originalTick, rows: null, out int natural);
            Witness($"unseeded history faction={Faction.loadID} nativeMatches={natural} unreadable={!readable} ordinaryCalls=unmeasured");
            GameTick.SetValue(clock, Now);
            dateOffset = (long)clock.TicksAbs - clock.TicksGame;
            ResetHistory();
            Seed(() =>
            {
                Record(Positive, Now - 2 * Today, 17, Faction);
                Record(Negative, Now - Today, -9, Faction);
            });
            Manager.GetRecent(Positive, 60 * Today, ticks, amounts, Faction);
            Expect(ticks.SequenceEqual(new[] { Now - 2 * Today }) && amounts.SequenceEqual(new[] { 17 }),
                "exact faction's seeded native record is missing");
            Witness($"verified native record faction={Faction.loadID} def={Positive.defName} tick={ticks[0]} amount={amounts[0]}");
        }

        internal Dialog_Diplomacy OpenDesk()
        {
            var desk = radio.OpenCallDesk();
            Expect(desk != null && Field<Faction>(desk, "faction") == Faction
                && Field<Func<bool>>(desk, "contextIsCurrent")?.Invoke() == true
                && Field<RimWorld.Planet.Settlement>(desk, "selectedTown") == null
                && Find.WindowStack.IsOpen(desk) && Find.WindowStack.GetsInput(desk),
                "stock job did not hand off to the exact supported live radio desk");
            Witness($"verified supported stock-call desk faction={Faction.loadID} pawn={Caller.thingIDNumber} console={Console.thingIDNumber}");
            return desk;
        }

        internal void ResetHistory() => Manager = history.historyEventsManager = new HistoryEventsManager();
        internal void SetManagerAvailable(bool available) => history.historyEventsManager = available ? Manager : null;
        internal string Row(HistoryEventDef def, int tick, int amount) =>
            $"{GenDate.DateFullStringAt(dateOffset + tick, Vector2.zero)} · {def.LabelCap} · Recorded adjustment {amount.ToStringWithSign()}";

        internal void SetCap(int? cap)
        {
            if (cap is int warm)
                cache[Faction] = new List<GoodwillSituationManager.CachedSituation> { new() { maxGoodwill = warm } };
            else cache.Remove(Faction);
        }

        private object MapFor(Faction target) => ((IDictionary)FactionEvents.GetValue(Manager))[target];
        private static PropertyInfo Indexer(object map) => map.GetType().GetProperty("Item", new[] { typeof(HistoryEventDef) });

        private static (List<int> Ticks, List<int> Amounts) Lists(object map, HistoryEventDef def)
        {
            object record = Indexer(map).GetValue(map, new object[] { def });
            return (Field<List<int>>(record, "ticksGame"), Field<List<int>>(record, "customGoodwill"));
        }

        internal (List<int> Ticks, List<int> Amounts) RecordLists(HistoryEventDef def) => Lists(MapFor(Faction), def);

        internal void SetAmounts(HistoryEventDef def, List<int> amounts)
        {
            object map = MapFor(Faction);
            var index = Indexer(map);
            object[] key = { def };
            object record = index.GetValue(map, key);
            AccessTools.Field(record.GetType(), "customGoodwill").SetValue(record, amounts);
            index.SetValue(map, record, key);
        }

        private string HistoryStamp()
        {
            var history = (IDictionary)FactionEvents.GetValue(Manager);
            var scoped = history.Keys.Cast<Faction>().Select(f => (f.loadID, history[f]));
            var maps = scoped.Append((-1, AccessTools.Field(typeof(HistoryEventsManager), "colonistEvents").GetValue(Manager)));
            return string.Join("|", maps.Select(m => $"{m.Item1}:" + string.Join(";", DefDatabase<HistoryEventDef>.AllDefsListForReading
                .Select(def => Lists(m.Item2, def))
                .Select(row => Join(row.Ticks) + "/" + Join(row.Amounts)))));
        }

        private static string Join<T>(IEnumerable<T> items) => items == null ? "(null)" : string.Join(",", items);

        private static object IdeologyStamp() => (Join(Find.IdeoManager.IdeosListForReading.Select(i =>
                (i.id, i.development?.Points, i.development?.lastTickRaidingApproved))),
            Join(Find.LetterStack.LettersListForReading.Select(l => l.ID)),
            Join(Field<List<Letter>>(Find.LetterStack, "letterQueue")?.Select(l => (l.ID, l.arrivalTick))));

        internal object Stamp(FactionRelation outward, FactionRelation inward)
        {
            var comp = LivingWorldComponent.Instance;
            string cacheStamp = Join(cache.Select(p => (p.Key.loadID, Join(p.Value?.Select(c =>
                (c.def?.defName, c.maxGoodwill, c.naturalGoodwillOffset))))));
            string ids = Join(typeof(UniqueIDsManager).GetFields(BindingFlags.Instance | BindingFlags.NonPublic)
                .Where(f => f.FieldType == typeof(int)).Select(f => f.GetValue(Find.UniqueIDsManager)));
            var log = comp.chronicle;
            return (outward.kind, outward.baseGoodwill, inward.kind, inward.baseGoodwill,
                history.historyEventsManager, HistoryStamp(), cacheStamp, DeedPlaceChecks.RandomStamp(),
                comp.IdHighWater, ids, Join(WorldParty.All.Select(p => p.ID)), Demands.ColonySilver(radio.Map), IdeologyStamp(),
                Join(Field<List<QueuedIncident>>(Find.Storyteller.incidentQueue, "queuedIncidents")?.Select(i => (i, i.RetryDurationTicks, i.TriedToFire))),
                log, log.Revision, Join(log.entries.Select(e => (e.id, e.text))), Join(log.PendingDigest), Join(log.FollowCandidates), Follows.Revision);
        }

        internal void Seed(Action write)
        {
            var before = IdeologyStamp();
            var hook = new Harmony("urekd.livingworld.test.dealings.fixture");
            hook.Patch(Notify, prefix: new HarmonyMethod(typeof(DealingsFixture), nameof(SkipNotify)));
            try { write(); }
            finally
            {
                GameTick.SetValue(clock, Now);
                hook.Unpatch(Notify, HarmonyPatchType.Prefix, hook.Id);
            }
            Expect(Equals(before, IdeologyStamp()), "fixture writes changed live ideology development or letters");
        }

        private static bool SkipNotify() => false;

        internal void Record(HistoryEventDef def, int tick, int amount, Faction target)
        {
            GameTick.SetValue(clock, tick);
            var owner = target != null ? target.Named(HistoryEventArgsNames.AffectedFaction) : Caller.Named(HistoryEventArgsNames.Doer);
            Manager.RecordEvent(new HistoryEvent(def, owner, amount.Named(HistoryEventArgsNames.CustomGoodwill)));
        }

        public void Dispose()
        {
            CommsHubChecks.OpenDesk?.Close(doCloseSound: false);
            Find.WindowStack.WindowOfType<Dialog_Negotiation>()?.Close(doCloseSound: false);
            if (history != null) history.historyEventsManager = originalManager;
            if (clock != null) GameTick.SetValue(clock, originalTick);
            try { radio?.Dispose(); }
            finally
            {
                if (originalCache != null)
                {
                    cache.Clear();
                    foreach (var saved in originalCache)
                    {
                        if (saved.Entry != null && !saved.Entry.SequenceEqual(saved.Values))
                        {
                            saved.Entry.Clear();
                            saved.Entry.AddRange(saved.Values);
                        }
                        cache.Add(saved.Target, saved.Entry);
                    }
                }
                if (radio?.Caller is Pawn caller)
                {
                    WorldPawns worldPawns = Find.WorldPawns;
                    if (worldPawns.Contains(caller)) worldPawns.RemoveAndDiscardPawnViaGC(caller);
                    else if (!caller.Discarded) caller.Discard(silentlyRemoveReferences: true);
                    Expect(!caller.Spawned && caller.Discarded
                        && !worldPawns.AllPawnsAliveOrDead.Any(p => p.thingIDNumber == caller.thingIDNumber), "fixture caller remained after teardown");
                }
            }
        }
    }

    internal sealed class DeskGui : IDisposable
    {
        internal readonly Dictionary<string, (Rect Rect, bool Active)> Buttons = new();
        internal readonly List<string> Labels = new();
        internal readonly Dictionary<string, Rect> LabelRects = new();
        private static DeskGui observing;
        private readonly Harmony hook = new("urekd.livingworld.test.dealings.gui");
        private readonly Dialog_Diplomacy desk;
        private readonly Rect body;

        internal DeskGui(Dialog_Diplomacy desk, Vector2? size = null)
        {
            this.desk = desk;
            body = new Rect(Vector2.zero, size ?? desk.InitialSize).ContractedBy(Window.StandardMargin).AtZero();
            hook.Patch(ButtonMethod, postfix: new HarmonyMethod(typeof(DeskGui), nameof(Button)));
            hook.Patch(LabelMethod, postfix: new HarmonyMethod(typeof(DeskGui), nameof(Label)));
        }

        private static void Button(Rect rect, string label, bool active)
        {
            if (observing != null && Event.current?.type == EventType.Repaint)
                observing.Buttons[label] = (rect, active);
        }

        private static void Label(Rect rect, string label)
        {
            if (observing == null || Event.current?.type != EventType.Repaint) return;
            observing.Labels.Add(label);
            if (label != null) observing.LabelRects[label] = rect;
        }

        internal void Paint()
        {
            Buttons.Clear();
            Labels.Clear();
            LabelRects.Clear();
            Draw(EventType.Repaint, new Vector2(-1f, -1f));
        }

        internal void Click(string label)
        {
            Expect(Buttons.TryGetValue(label, out var button), "cannot click missing control " + label);
            Draw(EventType.MouseDown, button.Rect.center);
            Draw(EventType.MouseUp, button.Rect.center);
            Paint();
        }

        internal void ScrollDown()
        {
            Draw(EventType.ScrollWheel, new Vector2(body.center.x, body.center.y), new Vector2(0f, 3f));
            Paint();
        }

        private void Draw(EventType type, Vector2 point, Vector2 delta = default)
        {
            var stack = Find.WindowStack;
            var saved = (Event.current, stack.currentlyDrawnWindow, desk.windowRect);
            observing = this;
            try
            {
                Event.current = new Event { type = type, mousePosition = point, button = 0, delta = delta };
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
        }
    }
}
