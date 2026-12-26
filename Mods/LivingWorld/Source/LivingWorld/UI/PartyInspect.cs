using HarmonyLib;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace LivingWorld;

// Vanilla draws only a label and buttons in the world inspect header.
[HarmonyPatch(typeof(WorldInspectPane), nameof(WorldInspectPane.DoInspectPaneButtons))]
internal static class PartyInspect
{
    private static void Postfix(Rect rect, ref float lineEndWidth)
    {
        if (Find.WorldSelector.SingleSelectedObject is not WorldParty party) return;
        if (!Camps.IsCamp(party) && !RaidBands.Is(party.kind) && party.kind != LWPartyDefOf.LW_Raiders) return;
        lineEndWidth += 24f;
        if (Event.current.type == EventType.Repaint)
            GUI.DrawTexture(new Rect(rect.width - lineEndWidth, 0f, 24f, 24f), party.ExpandingIcon);
    }
}
