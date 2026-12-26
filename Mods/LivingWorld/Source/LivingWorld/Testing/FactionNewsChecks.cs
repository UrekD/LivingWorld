using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;
using Verse.Sound;
using static LivingWorld.Testing.CommsHubChecks;
namespace LivingWorld.Testing;
public static partial class DiplomacyChecks
{
    static partial void RegisterFactionNews() =>
        AutoTest.Checks.Add(() => new[] { Run("Factions tab and radio desk paint and pin input", CheckFactionNews, "faction-news") }.Where(p => p != null));
    private static readonly List<string> NewsLabels = new();
    private static void RecordNewsLabel(string label) { if (Event.current?.type == EventType.Repaint) NewsLabels.Add(label); }
    private static void CheckFactionNews()
    {
        using var radio = new RadioFixture();
        radio.SetUp();
        var comp = LivingWorldComponent.Instance;
        Faction faction = radio.Faction, other = comp.factionStates.First(s => s.faction != faction && s.faction is { defeated: false }).faction;
        var state = comp.ExistingStateFor(faction);
        var original = (comp.chronicle, comp.followed, state.lastPlayerEnvoyTick, Follows.Revision);
        int majorCap = Tuning.T.maxMajorEntries;
        var window = (MainTabWindow_Chronicle)DefDatabase<MainButtonDef>.GetNamed("LW_Chronicle").TabWindow;
        var page = Field<List<ChroniclePage>>(window, "pages").OfType<Page_Factions>().Single();
        object Stamp() => (Traverse.Create(typeof(Rand)).Property("StateCompressed").GetValue<ulong>(),
            comp.IdHighWater, comp.factionStates.Count, comp.chronicle.Revision,
            Find.LetterStack.LettersListForReading.Count, WorldParty.All.Count, Follows.Revision);
        int oldTick = SimClock.TicksAbs - (Tuning.T.newsProtectDays + 2) * GenDate.TicksPerDay;
        ChronicleEntry Entry(int offset, string def, string text, Faction a, Faction b = null) =>
            new() { id = comp.IdHighWater + offset, ticksAbs = oldTick + offset, defName = def, text = text, factionA = a.loadID, factionB = b?.loadID ?? -1 };
        string Caption(ChronicleEntry e) => $"Latest recorded news · {e.DateString}\n{e.text}";
        var labels = AccessTools.Method(typeof(Widgets), nameof(Widgets.Label), new[] { typeof(Rect), typeof(string) });
        var observer = new Harmony("urekd.livingworld.test.newslabels");
        observer.Patch(labels, postfix: new HarmonyMethod(typeof(DiplomacyChecks), nameof(RecordNewsLabel)));
        try
        {
            var log = comp.chronicle = new ChronicleLog();
            var older = Entry(1, "LW_Unknown", "Faction news fixture: older player report", faction);
            older.involvesPlayer = true;
            var latest = Entry(2, "LW_Famine", string.Concat(Enumerable.Repeat("Faction news fixture: two exact factions. ", 35)).TrimEnd(), other, faction);
            log.entries.AddRange(new[] { older, latest, Entry(3, "LW_Famine", faction.Name, Faction.OfPlayer),
                Entry(4, "LW_Famine", "  ", faction), Entry(5, "LW_Unknown", "Ignored minor", faction) });
            log.FollowCandidates.Add(latest.id);
            log.followScannedId = log.entries.Last().id;
            state.lastPlayerEnvoyTick = Find.TickManager.TicksGame;
            var handoff = radio.Entry(radio.Dial());
            var before = log.Snapshot();
            object stamp = Stamp();
            handoff();
            var desk = OpenDesk;
            NewsGui(desk);
            bool hasBlocker = Field<string>(desk, "cannot") is string blocker && NewsLabels.Contains(blocker);
            Expect(hasBlocker && NewsLabels.Contains(Caption(latest)), "radio omitted the dated headline or blocker");
            desk.Close(doCloseSound: false);
            window.SelectPage(0);
            window.def.Worker.Activate();
            NewsLabels.Clear();
            NewsGui(window, click: true, tabFraction: 2.5f / 9f);
            Expect(NewsLabels.Count(label => label == Caption(latest)) == 2, "the Chronicle did not paint both tagged factions' headlines");
            Find.MainTabsRoot.EscapeCurrentTab();
            // This stamp covers the Factions tab and radio desk. Region and Markets retain their existing stock hover sounds.
            Expect(Equals(stamp, Stamp()) && before.pending.SequenceEqual(log.Snapshot().pending) && before.candidates.SequenceEqual(log.FollowCandidates),
                "opening, painting, hovering or closing the Factions tab or radio desk changed simulation state");
            Find.WindowStack.Add(desk);
            comp.followed = new();
            Find.WindowStack.Add(new Dialog_MessageBox("Cover"));
            Expect(!NewsGui(desk, click: true), "covered radio pin responded to input");
            Find.WindowStack.WindowOfType<Dialog_MessageBox>().Close(doCloseSound: false);
            Expect(NewsGui(desk, click: true) && Follows.Is(FollowKind.Faction, faction.loadID), "live radio pin did not follow the called faction");
            Expect(NewsGui(desk, click: true) && !Follows.Is(FollowKind.Faction, faction.loadID), "live radio pin did not unfollow the called faction");
            desk.Close(doCloseSound: false);

            Tuning.T.maxMajorEntries = 0;
            Traverse.Create(log).Method("Prune", false).GetValue();
            Expect(page.NewsFor(comp, faction) == Caption(older), "pruning did not expose the retained player report");
            Expect(page.NewsFor(comp, other) == "No recent report on record.", "a faction with no report did not show the quiet text");
            comp.chronicle = new ChronicleLog();
            NewsLabels.Clear();
            desk = radio.OpenCallDesk();
            Expect(desk != null, "the powered call did not reopen the radio desk");
            NewsGui(desk);
            Expect(NewsLabels.Contains("No recent report on record."), "the radio desk did not paint the quiet text");
        }
        finally
        {
            observer.Unpatch(labels, HarmonyPatchType.Postfix, observer.Id);
            NewsLabels.Clear();
            Tuning.T.maxMajorEntries = majorCap;
            (comp.chronicle, comp.followed, state.lastPlayerEnvoyTick, Follows.Revision) = original;
            Find.WindowStack.WindowOfType<Dialog_MessageBox>()?.Close(doCloseSound: false);
            Find.MainTabsRoot.EscapeCurrentTab();
        }
    }
}

internal static partial class CommsHubChecks
{
    internal static bool NewsGui(Window window, bool click = false, float? tabFraction = null)
    {
        var stack = Find.WindowStack;
        var saved = (Event.current, window.windowRect, stack.currentlyDrawnWindow);
        stack.currentlyDrawnWindow = window;
        // Tall enough for every card: the Factions page draws only those in view.
        window.windowRect = new Rect(Vector2.zero, window is MainTabWindow tabWindow ? new Vector2(tabWindow.RequestedTabSize.x, 100000f) : window.InitialSize);
        var body = window.windowRect.ContractedBy(Window.StandardMargin).AtZero();
        var mouse = new Vector2(tabFraction is float tab ? body.width * tab : body.xMax - 36f, 12f);
        int revision = Follows.Revision;
        try
        {
            foreach (var type in click ? new[] { EventType.MouseDown, EventType.MouseUp, EventType.Repaint } : new[] { EventType.Repaint })
            {
                Event.current = new Event { type = type, mousePosition = mouse };
                window.DoWindowContents(body);
                MouseoverSounds.ResolveFrame();
            }
            return Follows.Revision != revision;
        }
        finally { (Event.current, window.windowRect, stack.currentlyDrawnWindow) = saved; }
    }
    static partial void CheckExpiredFactionPin(Dialog_Diplomacy desk) =>
        Expect(Find.WindowStack.GetsInput(desk) && !NewsGui(desk, click: true), "expired radio pin did not reject input after re-enable");
}

public static partial class UiTour
{
    static partial void AddFactionNewsTour()
    {
        if (System.Environment.GetEnvironmentVariable("LIVINGWORLD_UI_TOUR_PEACE_ONLY") == "1") return;
        if (System.Environment.GetEnvironmentVariable("LIVINGWORLD_UI_TOUR_FACTION_NEWS_ONLY") == "1") steps.Clear();
        AddTraceStep("comms-faction-news", () =>
        {
            Expect(OpenDesk == null, "another desk was still open before the faction news call");
            var radio = new RadioFixture();
            HoldTraceFixture(radio.Dispose);
            radio.SetUp();
            LivingWorldComponent.Instance.ExistingStateFor(radio.Faction).lastPlayerEnvoyTick = Find.TickManager.TicksGame;
            var desk = radio.OpenCallDesk();
            Expect(desk != null && Field<Faction>(desk, "faction") == radio.Faction,
                "tour did not open the called faction's powered news desk");
        });
    }
}
