using System.Collections.Generic;
using Verse;

namespace LivingWorld;

public partial class Page_Factions
{
    private readonly Dictionary<int, (ChronicleEntry outcome, ChronicleEntry succession)> rulerGoals = new();
    private ChronicleLog rulerGoalLog;
    private int rulerGoalRevision = -1;

    public override void OnOpen()
    {
        radioPreview = null;
        radioOpening++;
        RefreshRulerGoals(null);
    }

    private void RefreshRulerGoals(ChronicleLog log)
    {
        int revision = log?.Revision ?? -1;
        if (rulerGoalLog == log && rulerGoalRevision == revision) return;
        rulerGoals.Clear();
        rulerGoalLog = log;
        rulerGoalRevision = revision;
        if (log?.entries == null) return;
        foreach (ChronicleEntry entry in log.entries)
        {
            if (entry == null || entry.factionA < 0 || string.IsNullOrWhiteSpace(entry.text)) continue;
            var history = rulerGoals.GetValueOrDefault(entry.factionA);
            switch (entry.defName)
            {
                case "LW_RulerGoalDone" or "LW_RulerGoalAbandoned" when IsLater(entry, history.outcome):
                    history.outcome = entry;
                    break;
                case "LW_LeaderChanged" when IsLater(entry, history.succession):
                    history.succession = entry;
                    break;
                default:
                    continue;
            }
            rulerGoals[entry.factionA] = history;
        }
    }

    private static bool IsLater(ChronicleEntry entry, ChronicleEntry previous) =>
        previous == null || entry.ticksAbs > previous.ticksAbs || (entry.ticksAbs == previous.ticksAbs && entry.id > previous.id);

    private (string outcome, string succession) RulerHistoryLabels(int factionId, ref string report)
    {
        if (!rulerGoals.TryGetValue(factionId, out var history)) return default;
        string outcome = HistoryLabel(history.outcome, "LW_RulerGoal_LastRecorded", ref report);
        string succession = history.succession != null && IsLater(history.succession, history.outcome)
            ? HistoryLabel(history.succession, "LW_RulerGoal_LastSuccession", ref report) : null;
        if ((outcome != null || succession != null) && report == FactionNews.Quiet) report = null;
        return (outcome, succession);
    }

    private static string HistoryLabel(ChronicleEntry entry, string caption, ref string report)
    {
        if (entry == null) return null;
        string date = entry.DateString;
        string body = "\n" + entry.text;
        if (report == "LW_FactionNews_Latest".Translate(date).Resolve() + body) report = null;
        return caption.Translate(date).Resolve() + body;
    }

    internal static string CurrentRulerLine(LivingWorldComponent comp, FactionState state)
    {
        var leader = state.faction.leader;
        if (leader?.Name == null) return null;
        return state.rulerThingId == leader.thingIDNumber ? Rulers.Line(comp, state)
            : $"{state.faction.LeaderTitle.CapitalizeFirst()}: {leader.Name.ToStringFull}";
    }
}
