using RimWorld;
using UnityEngine;
using Verse;

namespace LivingWorld;

public partial class Dialog_Diplomacy
{
    /// <summary>The header's link to the faction's card, left of the other header buttons (the title gives up the room).</summary>
    private void DrawProfileAction(Rect inRect, ref float titleWidth)
    {
        if (!LiveContext() || !FactionNews.IsLive(LivingWorldComponent.Instance, faction)) return;
        Text.Font = GameFont.Small;
        string label = "LW_Profile_Button".Translate();
        float width = Mathf.Min(titleWidth * 0.4f, Text.CalcSize(label).x + 20f);
        var button = new Rect(inRect.x + titleWidth - width, inRect.y, width, DealingsActionHeight);
        titleWidth -= width + 8f;
        bool clicked = Widgets.ButtonText(button, label, doMouseoverSound: false);
        Text.Font = GameFont.Medium;
        if (clicked && Find.WindowStack.GetsInput(this)) Dialog_FactionProfile.Open(faction);
    }
}
