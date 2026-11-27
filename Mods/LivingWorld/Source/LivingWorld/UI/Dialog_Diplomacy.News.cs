using System.Collections.Generic;
using RimWorld;
using UnityEngine;
using Verse;

namespace LivingWorld;

internal static class FactionNews
{
    internal static string Quiet => "LW_FactionNews_Quiet".Translate();

    internal static bool IsLive(LivingWorldComponent comp, Faction faction) =>
        faction is { loadID: >= 0, def: not null, IsPlayer: false, defeated: false }
        && comp?.world != null && comp.world == Find.World && Find.FactionManager != null
        && comp.FactionById(faction.loadID) == faction;

    private static bool Eligible(ChronicleEntry entry) =>
        Page_News.PassesNotableFilter(entry) && !string.IsNullOrWhiteSpace(entry.text);

    private static string Caption(ChronicleEntry entry) =>
        "LW_FactionNews_Latest".Translate(entry.DateString).Resolve() + "\n" + entry.text;

    internal static string Latest(ChronicleLog log, Faction faction)
    {
        var entries = log?.entries;
        if (entries != null)
            for (int i = entries.Count - 1; i >= 0; i--)
                if (entries[i]?.Concerns(faction) == true && Eligible(entries[i])) return Caption(entries[i]);
        return Quiet;
    }

    internal static void Rebuild(ChronicleLog log, Dictionary<int, string> reports)
    {
        reports.Clear();
        var entries = log?.entries;
        if (entries == null) return;
        for (int i = entries.Count - 1; i >= 0; i--)
        {
            ChronicleEntry entry = entries[i];
            if (!Eligible(entry)) continue;
            bool firstA = entry.factionA >= 0 && !reports.ContainsKey(entry.factionA);
            bool firstB = entry.factionB >= 0 && !reports.ContainsKey(entry.factionB);
            if (!firstA && !firstB) continue;
            string report = Caption(entry);
            if (firstA) reports.TryAdd(entry.factionA, report);
            if (firstB) reports.TryAdd(entry.factionB, report);
        }
    }
}

public partial class Dialog_Diplomacy
{
    private LivingWorldComponent newsWorld;
    private int newsFactionId = -1;
    private string newsReport;
    private Vector2 newsScroll;

    public override void PostOpen()
    {
        base.PostOpen();
        newsWorld = null;
        newsReport = null;
        newsScroll = Vector2.zero;
        var comp = LivingWorldComponent.Instance;
        // Radio uses the source predicate without a selected town.
        if (contextIsCurrent == null || selectedTown != null || !LiveContext() || !FactionNews.IsLive(comp, faction)) return;
        newsWorld = comp;
        newsFactionId = faction.loadID;
        newsReport = FactionNews.Latest(comp.chronicle, faction);
    }

    private bool CanFollowFactionNews() =>
        newsWorld != null && newsWorld == LivingWorldComponent.Instance && faction.loadID == newsFactionId
        && Find.WindowStack is WindowStack stack && stack.IsOpen(this) && stack.GetsInput(this) && LiveContext();

    partial void DrawFactionNewsPin(Rect inRect, ref float titleWidth)
    {
        if (newsReport == null) return;
        var pin = new Rect(inRect.xMax - 48f, inRect.y, 24f, 24f);
        titleWidth = pin.xMin - inRect.x - 4f;
        if (CanFollowFactionNews())
            FollowButton.Draw(pin, FollowKind.Faction, faction.loadID, faction.Name, doMouseoverSound: false);
    }

    partial void DrawFactionNews(Rect inRect, ref float y)
    {
        if (newsReport == null) return;
        const float maxReportHeight = 100f, optionsSpace = 100f, gap = 10f;
        float available = Mathf.Min(maxReportHeight, inRect.yMax - y - optionsSpace - gap);
        if (available <= 0f) return;
        float height = Text.CalcHeight(newsReport, inRect.width);
        if (height <= available)
            Widgets.Label(new Rect(inRect.x, y, inRect.width, height), newsReport);
        else
        {
            float width = inRect.width - 16f;
            var content = new Rect(0f, 0f, width, Text.CalcHeight(newsReport, width));
            Widgets.BeginScrollView(new Rect(inRect.x, y, inRect.width, available), ref newsScroll, content);
            Widgets.Label(content, newsReport);
            Widgets.EndScrollView();
        }
        y += Mathf.Min(height, available) + gap;
    }
}
