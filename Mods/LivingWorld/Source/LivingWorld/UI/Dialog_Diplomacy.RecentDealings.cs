using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using RimWorld;
using UnityEngine;
using Verse;

namespace LivingWorld;

public partial class Dialog_Diplomacy
{
    internal readonly record struct DealingsRow(int TickGame, HistoryEventDef Reason, int RecordedAdjustment);

    private sealed record DealingsSnapshot(IReadOnlyList<DealingsRow> Rows, long DateOffset,
        FactionRelationKind? Relation, int? Goodwill, bool HistoryReadable);

    private const int DealingsLimit = 8, DealingsDuration = 60 * GenDate.TicksPerDay;
    private const float DealingsActionHeight = 32f;
    private DealingsSnapshot dealings;
    private Vector2 dealingsScroll;

    private void ResetRecentDealings()
    {
        dealings = null;
        dealingsScroll = Vector2.zero;
    }

    public override void PostClose()
    {
        ResetRecentDealings();
        base.PostClose();
    }

    private bool OwnsDealingsInput(WindowStack stack, int opening) =>
        LiveContext() && faction.HasGoodwill && ID == opening && stack != null && stack == Find.WindowStack
        && stack.IsOpen(this) && stack.GetsInput(this);

    private bool DrawRecentDealingsAction(Rect inRect, ref float titleWidth)
    {
        if (contextIsCurrent == null || selectedTown != null || !faction.HasGoodwill) return false;
        var stack = Find.WindowStack;
        int opening = ID;
        Text.Font = GameFont.Small;
        string label = "LW_Dealings_Open".Translate();
        float width = Mathf.Min(titleWidth * 0.5f, Text.CalcSize(label).x + 20f);
        var button = new Rect(inRect.x + titleWidth - width, inRect.y, width, DealingsActionHeight);
        titleWidth -= width + 8f;
        bool clicked = Widgets.ButtonText(button, label, doMouseoverSound: false);
        Text.Font = GameFont.Medium;
        if (!clicked || !OwnsDealingsInput(stack, opening) || dealings != null) return false;

        TickManager clock = Find.TickManager;
        int now = clock?.TicksGame ?? 0;
        long dateOffset = (long)(clock?.TicksAbs ?? 0) - now;
        var rows = new List<DealingsRow>(DealingsLimit);
        bool readable = clock != null && ReadDealings(Find.History?.historyEventsManager, faction, now, rows, out _);
        var relation = Faction.OfPlayerSilentFail is Faction player ? faction.RelationWith(player, allowNull: true) : null;
        int? cap = relation == null ? null : PlayerDiplomacy.PreviewGoodwillCap(faction);
        int? goodwill = cap is int cachedCap ? Math.Min(relation.baseGoodwill, cachedCap) : null;
        if (!OwnsDealingsInput(stack, opening) || dealings != null) return false;
        dealings = new DealingsSnapshot(rows, dateOffset, relation?.kind, goodwill, readable);
        return true;
    }

    private void DrawRecentDealings(Rect inRect, DealingsSnapshot snapshot)
    {
        const float closeSpace = 24f, footerHeight = 32f, gap = 8f;
        var stack = Find.WindowStack;
        int opening = ID;
        var close = new Rect(inRect.xMax - 18f, inRect.y, 18f, 18f);
        if (Widgets.ButtonImage(close, TexButton.CloseXSmall, doMouseoverSound: false)
            && OwnsDealingsInput(stack, opening))
        {
            Close(doCloseSound: false);
            return;
        }

        string title = "LW_Dealings_Title".Translate(faction.Name.Named("FACTION"));
        string standing = snapshot.Relation is not FactionRelationKind kind ? "LW_Dealings_NoStanding".Translate()
            : snapshot.Goodwill is int goodwill ? "LW_Dealings_WarmStanding".Translate(
                kind.GetLabelCap().Named("RELATION"), goodwill.ToStringWithSign().Named("GOODWILL"))
            : "LW_Dealings_ColdStanding".Translate(kind.GetLabelCap().Named("RELATION"));

        var lines = new List<string>(DealingsLimit + 3) { "LW_Dealings_Scope".Translate(), standing };
        foreach (DealingsRow row in snapshot.Rows)
            lines.Add("LW_Dealings_Row".Translate(GenDate.DateFullStringAt(snapshot.DateOffset + row.TickGame, Vector2.zero).Named("DATE"),
                row.Reason.LabelCap.Named("REASON"), row.RecordedAdjustment.ToStringWithSign().Named("AMOUNT")));
        if (snapshot.Rows.Count == 0)
            lines.Add((snapshot.HistoryReadable ? "LW_Dealings_Quiet" : "LW_Dealings_Unavailable").Translate());

        var area = new Rect(inRect.x, inRect.y, Mathf.Max(0f, inRect.width - closeSpace),
            Mathf.Max(0f, inRect.height - footerHeight - gap));
        float width = Mathf.Max(1f, area.width - 16f);
        Text.Font = GameFont.Medium;
        float titleHeight = Text.CalcHeight(title, width);
        Text.Font = GameFont.Small;
        float total = titleHeight + gap;
        foreach (string line in lines) total += Text.CalcHeight(line, width) + gap;

        Widgets.BeginScrollView(area, ref dealingsScroll, new Rect(0f, 0f, width, total));
        Text.Font = GameFont.Medium;
        Widgets.Label(new Rect(0f, 0f, width, titleHeight), title);
        Text.Font = GameFont.Small;
        float y = titleHeight + gap;
        foreach (string line in lines)
        {
            float height = Text.CalcHeight(line, width);
            Widgets.Label(new Rect(0f, y, width, height), line);
            y += height + gap;
        }
        Widgets.EndScrollView();

        string back = "LW_Dealings_Back".Translate();
        var button = new Rect(inRect.x, inRect.yMax - footerHeight,
            Mathf.Min(inRect.width, Text.CalcSize(back).x + 24f), footerHeight);
        if (Widgets.ButtonText(button, back, doMouseoverSound: false)
            && ReferenceEquals(dealings, snapshot) && OwnsDealingsInput(stack, opening))
            ResetRecentDealings();
    }

    private static readonly Type NativeRecord = typeof(HistoryEventsManager).GetNestedType("HistoryEventRecords", BindingFlags.NonPublic);
    private static readonly Type NativeMap = NativeRecord?.IsValueType == true
        ? typeof(DefMap<,>).MakeGenericType(typeof(HistoryEventDef), NativeRecord) : null;
    private static readonly FieldInfo FactionHistory = NativeMap == null ? null : HistoryField(typeof(HistoryEventsManager),
        "eventsAffectingFaction", typeof(Dictionary<,>).MakeGenericType(typeof(Faction), NativeMap));
    private static readonly PropertyInfo HistoryIndex = NativeMap?.GetProperty("Item", NativeRecord, new[] { typeof(HistoryEventDef) });
    private static readonly FieldInfo HistoryTicks = HistoryField(NativeRecord, "ticksGame", typeof(List<int>));
    private static readonly FieldInfo HistoryAmounts = HistoryField(NativeRecord, "customGoodwill", typeof(List<int>));

    private static FieldInfo HistoryField(Type owner, string name, Type type) =>
        owner?.GetField(name, BindingFlags.DeclaredOnly | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
            is FieldInfo field && field.FieldType == type ? field : null;

    internal static bool ReadDealings(HistoryEventsManager manager, Faction target, int now, List<DealingsRow> rows, out int matches)
    {
        matches = 0;
        if (manager == null || FactionHistory == null || HistoryIndex?.GetMethod is not { IsPublic: true, IsStatic: false }
            || HistoryTicks == null || HistoryAmounts == null) return false;

        object records = null;
        try
        {
            if (FactionHistory.GetValue(manager) is not IDictionary history) return false;
            foreach (object key in history.Keys)
            {
                if (!ReferenceEquals(key, target)) continue;
                records = history[key];
                if (records == null) return false;
                break;
            }
        }
        catch (Exception) { return false; }
        if (records == null) return true;

        bool complete = true;
        foreach (HistoryEventDef def in DefDatabase<HistoryEventDef>.AllDefsListForReading)
            if (!ReadDealingsDef(records, def, now, rows, ref matches)) complete = false;
        return complete;
    }

    private static bool ReadDealingsDef(object map, HistoryEventDef def, int now, List<DealingsRow> rows, ref int matches)
    {
        List<int> ticks, amounts;
        try
        {
            object record = HistoryIndex.GetValue(map, new object[] { def });
            ticks = (List<int>)HistoryTicks.GetValue(record);
            amounts = (List<int>)HistoryAmounts.GetValue(record);
        }
        catch (Exception) { return false; }
        if (ticks == null && amounts == null) return true;
        if (ticks == null || amounts == null || ticks.Count != amounts.Count) return false;

        // Validate the entire definition before projecting any pairs. The native writer can trim only the ticks.
        int prior = -1;
        for (int i = 0; i < ticks.Count; i++)
        {
            int tick = ticks[i];
            if ((tick == int.MinValue) != (amounts[i] == int.MinValue)) return false;
            if (tick < 0 || tick > now) continue;
            if (tick < prior) return false;
            prior = tick;
        }

        int cutoff = Math.Max(0, now - DealingsDuration);
        for (int i = ticks.Count - 1; i >= 0; i--)
        {
            int tick = ticks[i], amount = amounts[i];
            if (tick < cutoff || tick > now || amount == 0) continue;
            matches++;
            if (rows == null) continue;
            int position = 0;
            while (position < rows.Count)
            {
                DealingsRow other = rows[position];
                if (tick > other.TickGame || (tick == other.TickGame
                    && StringComparer.Ordinal.Compare(def.defName, other.Reason.defName) < 0)) break;
                position++;
            }
            if (position == DealingsLimit) continue;
            if (rows.Count == DealingsLimit) rows.RemoveAt(DealingsLimit - 1);
            rows.Insert(position, new DealingsRow(tick, def, amount));
        }
        return true;
    }
}
