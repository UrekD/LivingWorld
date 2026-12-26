using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace LivingWorld;

/// <summary>A town's name leads to its story page (<see cref="Dialog_TownStory"/>): the one way every card and page does it.</summary>
internal static class TownLink
{
    /// <summary>Makes a name just drawn at the left of <paramref name="rect"/> a link; before the row's own button, so its click comes first.</summary>
    internal static void Over(Rect rect, string shown, Settlement town)
    {
        var hit = new Rect(rect.x, rect.y, Mathf.Min(rect.width, Text.CalcSize(shown).x), rect.height);
        if (Mouse.IsOver(hit))
        {
            Widgets.DrawHighlight(hit);
            TooltipHandler.TipRegion(hit, Tip(town.LabelCap));
        }
        if (Widgets.ButtonInvisible(hit, doMouseoverSound: false)) Open(town);
    }

    internal static string Tip(string town) => "LW_TownStory_ButtonTip".Translate(town).Resolve();

    /// <summary>Opens the town's story; false when the town is gone.</summary>
    internal static bool Open(WorldObject town) => town is Settlement && Dialog_TownStory.Open(town.Tile);
}
