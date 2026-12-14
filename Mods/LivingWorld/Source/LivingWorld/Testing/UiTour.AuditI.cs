using System;
using System.Linq;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;

namespace LivingWorld.Testing;

public static partial class UiTour
{
    [HarmonyPatch(typeof(UiTour), nameof(Build))]
    private static class AuditAid
    {
        private static bool Prepare() => AuditSettings.Prepare();

        private static void Postfix()
        {
            steps.Add(("audit-aid", () =>
            {
                Find.MainTabsRoot.EscapeCurrentTab(false);
                HoldTraceFixture(() =>
                {
                    Find.MainTabsRoot.EscapeCurrentTab(false);
                    CleanUpMatters();
                });
                OpenMatters(DefDatabase<MainButtonDef>.GetNamed("LW_Chronicle"));
                if (!AidRequests.IsCurrent(mattersAid, Find.TickManager.TicksGame))
                    throw new InvalidOperationException("I5 no valid aid fixture");
            }));
        }
    }

    [HarmonyPatch(typeof(MainTabsRoot), nameof(MainTabsRoot.SetCurrentTab))]
    private static class AuditIssuer
    {
        private static bool Prepare() => AuditSettings.Prepare();
        private static void Prefix(MainButtonDef tab)
        {
            if (tab?.defName != "LW_Chronicle" || mattersAid is not { issuerFactionId: < 0 }
                || step < 0 || step >= steps.Count || steps[step].name is not ("open-matters" or "audit-aid")) return;
            var town = AgencyChecks.TradeMemoryFixture.FindTown()?.Settlement ?? throw new InvalidOperationException("I5 no friendly town");
            mattersAid.settlementId = town.ID;
            mattersAid.settlementName = town.Label;
            mattersAid.issuerFactionId = town.Faction.loadID;
            mattersAid.commodity = NoticesChecks.AidGood;
        }
    }

    [HarmonyPatch(typeof(Page_Region), nameof(Page_Region.Draw))]
    private static class AuditAidRepaint
    {
        private static bool Prepare() => AuditSettings.Prepare();
        private static void Postfix(Page_Region __instance)
        {
            if (step < 0 || step >= steps.Count || steps[step].name != "audit-aid" || Event.current?.type != EventType.Repaint
                || mattersAid == null || mattersAid.issuerFactionId < 0) return;
            bool Listed() => __instance.matters.Any(m => m.kind == MatterKind.Aid && m.sortId == mattersAid.id
                || m.groupedAfter?.Any(g => g.kind == MatterKind.Aid && g.sortId == mattersAid.id) == true);
            if (!Listed()) throw new InvalidOperationException("I5 aid not visible");
            int issuer = mattersAid.issuerFactionId;
            void Refresh() => __instance.RefreshMatters(Find.TickManager.TicksGame, Time.realtimeSinceStartup,
                false, LivingWorldComponent.Instance.chronicle.Revision);
            try
            {
                mattersAid.issuerFactionId = -1;
                Refresh();
                if (Listed()) throw new InvalidOperationException("I5 stale aid after invalidation");
            }
            finally
            {
                mattersAid.issuerFactionId = issuer;
                Refresh();
            }
            if (!Listed()) throw new InvalidOperationException("I5 restored aid not visible");
        }
    }
}
