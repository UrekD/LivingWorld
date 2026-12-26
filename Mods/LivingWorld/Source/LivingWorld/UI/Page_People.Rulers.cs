using System;
using System.Collections.Generic;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace LivingWorld;

public partial class Page_People
{
    private const float RulerHeaderHeight = 30f, RulerMaxBodyHeight = 160f, HintHeight = 72f;
    private bool rulersOpen;
    private Vector2 rulerScroll;
    private ChronicleLog rulerLog;
    private int rulerRevision = -1;
    private readonly Dictionary<int, ChronicleEntry> rulerSuccessions = new();

    /// <summary>A live ruler, the recorded facts drawn beside them and the living heir of their house. This is a view model only: no figure or save state.</summary>
    internal sealed class RulerRow
    {
        internal FactionState State;
        internal Pawn Person;
        internal Settlement Home;
        internal ChronicleEntry Since;
        internal Figure Known, Heir;
    }

    private List<RulerRow> shownRulers;
    private LivingWorldComponent shownFor;
    private float shownAt;

    /// <summary>The rows the page draws, at most half a second old: the page is drawn twice a frame. A link to follow reads them anew.</summary>
    private List<RulerRow> ShownRulers(LivingWorldComponent comp)
    {
        float now = Time.realtimeSinceStartup;
        if (shownRulers != null && scrollToFigure == -1 && shownFor == comp && now - shownAt < Page_Region.RebuildSeconds) return shownRulers;
        (shownFor, shownAt) = (comp, now);
        return shownRulers = RulerRows(comp);
    }

    /// <summary>Current rulers, with the seat of their house (without one: their largest live town) and the latest succession entry that names this ruler.</summary>
    internal List<RulerRow> RulerRows(LivingWorldComponent comp) => RulerRows(comp, comp?.chronicle);

    internal List<RulerRow> RulerRows(LivingWorldComponent comp, ChronicleLog log)
    {
        var rows = new List<RulerRow>();
        if (comp?.factionStates == null) return rows;
        RefreshRulerSuccessions(log);
        var homes = new Dictionary<Faction, CompSettlementLife>();
        var seats = new Dictionary<Faction, Settlement>();
        foreach (CompSettlementLife life in ChroniclePage.LiveSettlements())
        {
            Settlement town = life?.Settlement;
            Faction faction = town?.Faction;
            if (faction == null) continue;
            if (Houses.For(comp.ExistingStateFor(faction)) is { } house && house.seatId == town.ID) seats[faction] = town;
            if (!homes.TryGetValue(faction, out CompSettlementLife best) || life.population > best.population)
                homes[faction] = life;
        }
        foreach (FactionState state in comp.factionStates)
        {
            Faction faction = state?.faction;
            Pawn leader = faction?.leader;
            if (leader == null || leader.Dead || leader.Discarded || leader.Name == null || !FactionNews.IsLive(comp, faction)) continue;
            Figure known = null;
            foreach (Figure figure in comp.figures)
                if (figure.pawn == leader) { known = figure; break; }
            rulerSuccessions.TryGetValue(faction.loadID, out ChronicleEntry succession);
            Figure heir = LivingWorldMod.Settings.figures && Houses.For(state) is { } record && Houses.HeirAlive(comp, record) ? record.HeirFigure(comp) : null;
            ChronicleEntry since = IsCurrentSuccession(state, leader, succession) ? succession : null;
            rows.Add(new RulerRow
            {
                State = state,
                Person = leader,
                Home = seats.TryGetValue(faction, out Settlement seat) ? seat : homes.TryGetValue(faction, out CompSettlementLife home) ? home.Settlement : null,
                Since = since,
                Known = known,
                Heir = heir == null || heir.pawn == leader || heir.name.NullOrEmpty() ? null : heir,
            });
        }
        return rows;
    }

    private void RefreshRulerSuccessions(ChronicleLog log)
    {
        int revision = log?.Revision ?? -1;
        if (rulerLog == log && rulerRevision == revision) return;
        rulerLog = log;
        rulerRevision = revision;
        rulerSuccessions.Clear();
        if (log?.entries == null) return;
        foreach (ChronicleEntry entry in log.entries)
        {
            if (entry == null || entry.factionA < 0 || entry.defName is not ("LW_LeaderChanged" or "LW_GuestHeirRules")) continue;
            if (!rulerSuccessions.TryGetValue(entry.factionA, out ChronicleEntry previous) || IsLaterRulerEntry(entry, previous))
                rulerSuccessions[entry.factionA] = entry;
        }
    }

    private static bool IsLaterRulerEntry(ChronicleEntry entry, ChronicleEntry previous) =>
        previous == null || entry.ticksAbs > previous.ticksAbs
        || (entry.ticksAbs == previous.ticksAbs && entry.id > previous.id);

    private static bool IsCurrentSuccession(FactionState state, Pawn leader, ChronicleEntry entry)
    {
        string name = leader.Name?.ToStringFull;
        return entry != null && name != null && state.lastLeaderThingId == leader.thingIDNumber
            && state.lastLeaderName == name && entry.text != null
            && entry.text.Contains(name, StringComparison.Ordinal);
    }

    /// <summary>A link to someone the main list leaves out opens the group at their row; without a row there the main list takes them in.</summary>
    private void FollowLinkToGroup(LivingWorldComponent comp, List<RulerRow> rows, float contentWidth)
    {
        if (scrollToFigure == -1 || Figures.ById(scrollToFigure) is not { } figure || !Figures.UnmetHeir(comp, figure)) return;
        int at = rows.FindIndex(row => row.Known == figure || row.Heir == figure);
        if (at < 0)
        {
            strayFigure = figure.id;
            return;
        }
        scrollToFigure = -1;
        rulersOpen = true;
        rulerScroll.y = 0f; // DrawRulers keeps it inside the list
        for (int i = 0; i < at; i++) rulerScroll.y += RulerRowHeight(contentWidth, rows[i].Heir != null);
    }

    internal static float RulerRowHeight(float contentWidth, bool heir = false) =>
        contentWidth < NarrowWidth ? (heir ? 90f : 64f) : heir ? 64f : 48f;

    /// <summary>The line under a ruler with the heir of the house, and the pin beside it.</summary>
    internal static (Rect heir, Rect pin) HeirHitRects(Rect row, float contentWidth)
    {
        Rect inner = row.ContractedBy(6f);
        var heir = new Rect(inner.x, inner.y + (contentWidth < NarrowWidth ? 52f : 26f), Mathf.Clamp(inner.width - 26f, 1f, 400f), 22f);
        return (heir, new Rect(heir.xMax + 4f, heir.y, 22f, 22f));
    }

    internal static (Rect person, Rect home) RulerHitRects(Rect row, float contentWidth, bool heir = false)
    {
        Rect inner = row.ContractedBy(6f);
        if (contentWidth < NarrowWidth)
        {
            float full = Mathf.Max(1f, inner.width);
            return (new Rect(inner.x, inner.y, full, 22f), new Rect(inner.x, inner.y + 26f, full, 22f));
        }
        float gap = 12f;
        float width = Mathf.Max(1f, (inner.width - gap) / 2f);
        float homeX = inner.x + width + gap;
        float height = heir ? 22f : inner.height;
        return (new Rect(inner.x, inner.y, width, height),
            new Rect(homeX, inner.y, Mathf.Max(1f, inner.xMax - homeX), height));
    }

    private float RulersHeight(IReadOnlyList<RulerRow> rows, float contentWidth, float freeHeight)
    {
        if (rows.Count == 0) return 0f;
        if (!rulersOpen) return RulerHeaderHeight;
        float body = 0f;
        foreach (RulerRow row in rows) body += RulerRowHeight(contentWidth, row.Heir != null);
        return RulerHeaderHeight + Mathf.Min(Mathf.Max(RulerMaxBodyHeight, freeHeight), body);
    }

    internal static (int first, int end) VisibleRulers(float[] offsets, float top, float height)
    {
        int first = 0, count = offsets.Length - 1;
        while (first < count && offsets[first + 1] - 4f <= top) first++;
        int end = first;
        while (end < count && offsets[end] < top + height) end++;
        return (first, end);
    }

    private void DrawRulers(Rect rect, IReadOnlyList<RulerRow> rows)
    {
        string heading = (rulersOpen ? "− " : "+ ") + "LW_People_Rulers".Translate().Resolve();
        Rect header = new(rect.x, rect.y, rect.width, RulerHeaderHeight);
        if (Widgets.ButtonInvisible(header)) rulersOpen = !rulersOpen;
        GameFont previous = Text.Font;
        Text.Font = GameFont.Small;
        Widgets.Label(header, heading);
        if (!rulersOpen || rect.height <= RulerHeaderHeight) { Text.Font = previous; return; }
        float width = Mathf.Max(1f, rect.width - 16f);
        var offsets = new float[rows.Count + 1];
        for (int i = 0; i < rows.Count; i++) offsets[i + 1] = offsets[i] + RulerRowHeight(width, rows[i].Heir != null);
        var view = new Rect(0f, 0f, width, offsets[^1]);
        Rect body = new(rect.x, rect.y + RulerHeaderHeight, rect.width, rect.height - RulerHeaderHeight);
        rulerScroll.y = Mathf.Clamp(rulerScroll.y, 0f, Mathf.Max(0f, view.height - body.height));
        Widgets.BeginScrollView(body, ref rulerScroll, view);
        var (first, end) = VisibleRulers(offsets, rulerScroll.y, body.height);
        for (int i = first; i < end; i++)
        {
            DrawRulerRow(new Rect(0f, offsets[i], width, offsets[i + 1] - offsets[i] - 4f), width, rows[i]);
        }
        Widgets.EndScrollView();
        Text.Font = previous;
    }

    private void DrawRulerRow(Rect row, float width, RulerRow ruler)
    {
        Widgets.DrawMenuSection(row);
        if (markedFigure != -1 && (ruler.Known?.id == markedFigure || ruler.Heir?.id == markedFigure)) Widgets.DrawHighlightSelected(row);
        LivingWorldComponent comp = LivingWorldComponent.Instance;
        bool listed = ruler.Known != null && InMainList(comp, ruler.Known);
        var (person, home) = RulerHitRects(row, width, ruler.Heir != null);
        string name = ruler.Person.Name?.ToStringFull ?? ruler.Person.LabelShort;
        string title = ruler.State.faction.LeaderTitle ?? "?";
        string people = ruler.State.faction.Name ?? "?";
        string nameLine = "LW_People_RulerName".Translate(name.Named("NAME"), title.Named("TITLE"), people.Named("PEOPLE")).Resolve();
        string homeLabel = ruler.Home?.Label ?? "LW_People_RulerNoHome".Translate().Resolve();
        string detail = ruler.Since == null
            ? "LW_People_RulerHomeUnknown".Translate(homeLabel.Named("HOME")).Resolve()
            : "LW_People_RulerHome".Translate(homeLabel.Named("HOME"), ruler.Since.DateString.Named("DATE")).Resolve();
        Text.Font = GameFont.Small;
        Widgets.Label(person, nameLine.Truncate(person.width));
        Widgets.Label(home, detail.Truncate(home.width));

        bool personLink = listed || ruler.Person is { Spawned: true, Dead: false, Discarded: false };
        bool homeLink = ruler.Home is { Spawned: true, Destroyed: false } && Find.World != null && WorldParty.VisibleOnLayer(ruler.Home);
        if (personLink && Mouse.IsOver(person))
        {
            Widgets.DrawHighlight(person);
            TooltipHandler.TipRegion(person, "LW_People_JumpPerson".Translate());
        }
        if (homeLink && Mouse.IsOver(home))
        {
            Widgets.DrawHighlight(home);
            TooltipHandler.TipRegion(home, "LW_People_JumpHome".Translate());
        }
        if (personLink && Widgets.ButtonInvisible(person, doMouseoverSound: false))
        {
            if (listed) ScrollToFigure(ruler.Known.id);
            else if (ruler.Person.Spawned) CameraJumper.TryJumpAndSelect(ruler.Person);
        }
        if (homeLink && Widgets.ButtonInvisible(home, doMouseoverSound: false))
            CameraJumper.TryJumpAndSelect(ruler.Home);
        if (ruler.Heir != null) DrawHeir(comp, row, width, ruler.Heir);
    }

    /// <summary>The heir's name leads to their row in the main list, when they have one; the pin follows them here too.</summary>
    private void DrawHeir(LivingWorldComponent comp, Rect row, float width, Figure heir)
    {
        var (name, pin) = HeirHitRects(row, width);
        string line = "LW_People_RulerHeir".Translate(heir.name.Named("NAME")).Resolve();
        string shown = line.Truncate(name.width);
        Widgets.Label(name, shown);
        FollowButton.Draw(pin, FollowKind.Figure, heir.id, heir.name, doMouseoverSound: false);
        if (!InMainList(comp, heir))
        {
            if (shown != line) TooltipHandler.TipRegion(name, line);
            return;
        }
        if (Mouse.IsOver(name))
        {
            Widgets.DrawHighlight(name);
            TooltipHandler.TipRegion(name, "LW_People_JumpPerson".Translate());
        }
        if (Widgets.ButtonInvisible(name, doMouseoverSound: false)) ScrollToFigure(heir.id);
    }
}
