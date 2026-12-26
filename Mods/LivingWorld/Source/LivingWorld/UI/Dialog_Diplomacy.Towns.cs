using System;
using System.Collections.Generic;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace LivingWorld;

public partial class Dialog_Diplomacy
{
    internal readonly record struct TownRow(Settlement Town, int Id, string Label, float? Distance);

    private sealed record TownsSnapshot(IReadOnlyList<TownRow> Rows, int Hidden, string HomeLabel);

    private const int TownsLimit = 30;
    private const float TownRowHeight = 30f, TownPinSize = 24f;
    private TownsSnapshot towns;
    private int townsOpening;
    private Vector2 townsScroll;

    private void ResetTowns()
    {
        towns = null;
        townsScroll = Vector2.zero;
    }

    /// <summary>A read of the world: the faction's active Surface towns, nearest the home first (by name when there is no home).</summary>
    internal static List<TownRow> BuildTownRows(Faction faction, FactionState state, Map home, out int hidden)
    {
        hidden = 0;
        var rows = new List<TownRow>();
        PlanetLayer layer = home?.Parent is { } parent ? Territory.LayerOf(parent.Tile) : Find.WorldGrid?.Surface;
        if (state == null || layer == null) return rows;
        foreach (CompSettlementLife life in state.settlements)
        {
            if (life is not { Active: true } || life.parent is not Settlement { Spawned: true, Destroyed: false } town
                || town.Faction != faction || Territory.LayerOf(town.Tile) != layer) continue;
            float? distance = home?.Parent is { } from ? Find.WorldGrid.ApproxDistanceInTiles(from.Tile, town.Tile) : null;
            rows.Add(new TownRow(town, town.ID, town.LabelCap, distance));
        }
        rows.Sort((a, b) =>
        {
            int order = a.Distance is float da ? da.CompareTo(b.Distance ?? da) : StringComparer.Ordinal.Compare(a.Label, b.Label);
            return order != 0 ? order : a.Id.CompareTo(b.Id);
        });
        if (rows.Count > TownsLimit)
        {
            hidden = rows.Count - TownsLimit;
            rows.RemoveRange(TownsLimit, hidden);
        }
        return rows;
    }

    private bool OwnsTownsInput(WindowStack stack, int opening) =>
        LiveContext() && ID == opening && stack != null && stack == Find.WindowStack && stack.IsOpen(this) && stack.GetsInput(this);

    private bool DrawTownsAction(Rect inRect, ref float titleWidth)
    {
        if (contextIsCurrent == null || selectedTown != null || !LiveContext()) return false;
        var stack = Find.WindowStack;
        int opening = ID;
        Text.Font = GameFont.Small;
        string label = "LW_Towns_Open".Translate();
        float width = Mathf.Min(titleWidth * 0.5f, Text.CalcSize(label).x + 20f);
        var button = new Rect(inRect.x + titleWidth - width, inRect.y, width, DealingsActionHeight);
        titleWidth -= width + 8f;
        bool clicked = Widgets.ButtonText(button, label, doMouseoverSound: false);
        Text.Font = GameFont.Medium;
        if (!clicked || !OwnsTownsInput(stack, opening) || towns != null) return false;

        Map home = PlayerDiplomacy.DeskHome();
        var rows = BuildTownRows(faction, LivingWorldComponent.Instance.ExistingStateFor(faction), home, out int hidden);
        if (!OwnsTownsInput(stack, opening) || towns != null) return false;
        townsOpening = opening;
        towns = new TownsSnapshot(rows, hidden, home?.Parent.Label);
        return true;
    }

    // Drawn only while it holds, so a stale row has no live pin; re-evaluated every draw, before Follows.Toggle.
    private bool CanPinTown(WindowStack stack, TownsSnapshot snapshot, TownRow row) =>
        ReferenceEquals(towns, snapshot) && OwnsTownsInput(stack, townsOpening)
        && row.Town is { Spawned: true, Destroyed: false } town && town.ID == row.Id && town.Faction == faction;

    private void DrawTowns(Rect inRect, TownsSnapshot snapshot)
    {
        const float closeSpace = 24f, footerHeight = 32f, gap = 8f;
        var stack = Find.WindowStack;
        int opening = townsOpening;
        var close = new Rect(inRect.xMax - 18f, inRect.y, 18f, 18f);
        if (Widgets.ButtonImage(close, TexButton.CloseXSmall, doMouseoverSound: false) && OwnsTownsInput(stack, opening))
        {
            Close(doCloseSound: false);
            return;
        }

        string title = "LW_Towns_Title".Translate(faction.Name.Named("FACTION"));
        string scope = (snapshot.HomeLabel == null ? "LW_Towns_ScopeNoHome" : "LW_Towns_ScopeHome").Translate(
            faction.Name.Named("FACTION"), (snapshot.HomeLabel ?? "").Named("HOME"));
        string pinning = "LW_Towns_Pinning".Translate();
        string tail = snapshot.Rows.Count == 0 ? "LW_Towns_Empty".Translate(faction.Name.Named("FACTION"))
            : snapshot.Hidden > 0 ? (snapshot.HomeLabel == null ? "LW_Towns_CapNoHome" : "LW_Towns_Cap").Translate(snapshot.Hidden.Named("COUNT")) : null;

        var area = new Rect(inRect.x, inRect.y, Mathf.Max(0f, inRect.width - closeSpace),
            Mathf.Max(0f, inRect.height - footerHeight - gap));
        float width = Mathf.Max(1f, area.width - 16f);
        Text.Font = GameFont.Medium;
        float titleHeight = Text.CalcHeight(title, width);
        Text.Font = GameFont.Small;
        float scopeHeight = Text.CalcHeight(scope, width), pinningHeight = Text.CalcHeight(pinning, width);
        float tailHeight = tail == null ? 0f : Text.CalcHeight(tail, width) + gap;
        float total = titleHeight + scopeHeight + pinningHeight + 3 * gap + snapshot.Rows.Count * TownRowHeight + tailHeight;

        Widgets.BeginScrollView(area, ref townsScroll, new Rect(0f, 0f, width, total));
        Text.Font = GameFont.Medium;
        Widgets.Label(new Rect(0f, 0f, width, titleHeight), title);
        Text.Font = GameFont.Small;
        float y = titleHeight + gap;
        Widgets.Label(new Rect(0f, y, width, scopeHeight), scope);
        y += scopeHeight + gap;
        Widgets.Label(new Rect(0f, y, width, pinningHeight), pinning);
        y += pinningHeight + gap;
        foreach (TownRow row in snapshot.Rows)
        {
            string text = row.Distance is float distance
                ? "LW_Towns_Row".Translate(row.Label.Named("TOWN"), Mathf.RoundToInt(distance).Named("DISTANCE")).Resolve() : row.Label;
            var pin = new Rect(width - TownPinSize, y + (TownRowHeight - TownPinSize) / 2f, TownPinSize, TownPinSize);
            var name = new Rect(0f, y, pin.xMin - gap, TownRowHeight);
            Text.Anchor = TextAnchor.MiddleLeft;
            Widgets.Label(name, text);
            Text.Anchor = TextAnchor.UpperLeft;
            if (CanPinTown(stack, snapshot, row))
            {
                FollowButton.Draw(pin, FollowKind.Town, row.Id, row.Label, doMouseoverSound: false);
                TownLink.Over(name, text, row.Town);
            }
            y += TownRowHeight;
        }
        if (tail != null) Widgets.Label(new Rect(0f, y, width, tailHeight - gap), tail);
        Widgets.EndScrollView();

        string back = "LW_Dealings_Back".Translate();
        var button = new Rect(inRect.x, inRect.yMax - footerHeight,
            Mathf.Min(inRect.width, Text.CalcSize(back).x + 24f), footerHeight);
        if (Widgets.ButtonText(button, back, doMouseoverSound: false)
            && ReferenceEquals(towns, snapshot) && OwnsTownsInput(stack, opening))
            ResetTowns();
    }
}
