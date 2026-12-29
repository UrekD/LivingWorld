using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using UnityEngine;
using Verse;

namespace LivingWorld.Testing;

public static partial class UiTour
{
    private static void AddFaithPage() => steps.Add(("faith-tab", FaithTabShot));

    /// <summary>faith-tab: the town's tab with the line of the colony's ideoligion under the faiths, brought by four people, one of them still at work.</summary>
    private static void FaithTabShot()
    {
        if (!AutoTest.BridgeFiredForTour)
        {
            nextFrame = FaithTabShot;
            return;
        }
        if (!Dlc.FaithSpread || Faction.OfPlayer.ideos?.PrimaryIdeo is not { } ours)
        {
            Log.Message("[LivingWorld:ui] faith tab: the part is off (no Ideology, classic mode or switched off), step skipped");
            return;
        }
        CloseDialogs();
        Find.MainTabsRoot.EscapeCurrentTab(playSound: false);
        LivingWorldComponent comp = LivingWorldComponent.Instance;
        CompSettlementLife s = comp.activeSettlements.FirstOrDefault(t => t.Active && Faiths.EnsureMix(t) && Faiths.OwnerFaith(t) != ours);
        if (s == null)
        {
            Log.Error("[LivingWorld:ui] faith tab: no town of another faith");
            return;
        }
        var tab = (WITab_SettlementLife)InspectTabManager.GetSharedInstance(typeof(WITab_SettlementLife));
        var saved = (comp.lw_preachers, s.faithKeys, s.faithShares, tab.marketGroupOpen, tab.historyGroupOpen, tab.TradeTourScroll);
        HoldTraceFixture(() =>
        {
            (comp.lw_preachers, s.faithKeys, s.faithShares, tab.marketGroupOpen, tab.historyGroupOpen, tab.TradeTourScroll) = saved;
            FaithSpread.ResetStatics();
            Faiths.TestInvalidate();
        });
        string faith = Faiths.KeyOf(ours);
        s.faithKeys = new List<string> { Faiths.KeyOf(Faiths.OwnerFaith(s)), faith };
        s.faithShares = new List<float> { 0.88f, 0.12f };
        comp.lw_preachers = new[] { "Hal", "Ree", "Tomas", "Ingrid" }.Select((name, i) => new PreacherRecord
        {
            pawnId = int.MaxValue - i, name = name, townId = s.Settlement.ID, faith = faith, left = i == 0 ? 3f : 0f, told = 1
        }).ToList();
        FaithSpread.ResetStatics();
        Faiths.TestInvalidate();
        Find.WorldSelector.ClearSelection();
        CameraJumper.TryShowWorld();
        CameraJumper.TryJumpAndSelect(s.Settlement);
        nextFrame = () =>
        {
            Find.World.UI.inspectPane.OpenTabType = typeof(WITab_SettlementLife);
            tab.marketGroupOpen = false;
            tab.historyGroupOpen = true;
            tab.TradeTourScroll = Vector2.zero;
            nextFrame = () =>
            {
                string line = FaithSpread.TabLine(s);
                using var spy = new ProfileGuiSpy();
                spy.Render(() => AccessTools.Method(typeof(WITab_SettlementLife), "FillTab").Invoke(tab, null));
                int at = line == null ? -1 : spy.Events.FindIndex(e => e.kind == "label" && e.text == line);
                if (at < 0 || Raw(line)) Log.Error("[LivingWorld:ui] faith tab: the line is missing or not translated: " + (line ?? "none"));
                else
                {
                    tab.TradeTourScroll = new Vector2(0f, Mathf.Max(0f, spy.Events[at].rect.y - 150f));
                    Log.Message("[LivingWorld:ui] faith tab: " + line);
                }
            };
        };
    }
}
