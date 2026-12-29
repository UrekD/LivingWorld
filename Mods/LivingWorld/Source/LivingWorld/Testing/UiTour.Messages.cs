using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;
using Verse.AI.Group;

namespace LivingWorld.Testing;

public static partial class UiTour
{
    // Keep only the messages emitted synchronously by the staged event. They can then be drawn
    // by the game's own Message.Draw for the whole shot without displacing live or archived messages.
    private static List<Message> collectingNotices;

    [HarmonyPatch(typeof(Messages), nameof(Messages.Message), typeof(Message), typeof(bool))]
    private static class CaptureTourNotice
    {
        private static bool Prepare() => (GenCommandLine.TryGetCommandLineArg("livingworld-plan", out string plan) && !plan.NullOrEmpty()
            ? plan : Environment.GetEnvironmentVariable("LIVINGWORLD_PLAN")) == "uitour";

        private static bool Prefix(Message msg)
        {
            if (collectingNotices == null) return true;
            collectingNotices.Add(msg);
            return false;
        }
    }

    private static void NoticePage(TourPage p, Action send)
    {
        collectingNotices = p.Notices = new List<Message>();
        try { send(); }
        finally { collectingNotices = null; }
        if (p.Notices.Count == 0) throw new InvalidOperationException("No message was sent");
        p.Watch = w => w is ImmediateWindow { layer: WindowLayer.Super };
        foreach (Message msg in p.Notices) p.Need(msg.text);
    }

    private static void RaidCostPage(TourPage p)
    {
        var comp = LivingWorldComponent.Instance;
        var s = comp.activeSettlements.First(t => t.Active && t.Settlement.Faction.HostileTo(Faction.OfPlayer));
        float old = s.garrison;
        p.Undo(() => s.garrison = old);
        s.garrison = 40f;
        var raid = new IncidentContext { kind = ContextKind.Raid, originId = s.Settlement.ID, partyId = int.MaxValue, lw_raidLost = 85f };
        InspectWorld(p, s.Settlement);
        NoticePage(p, () => AccessTools.Method(typeof(Bridge), "TellRaidCost").Invoke(null, new object[] { raid, comp }));
        p.Need(s.Settlement.Label, "85", "40");
    }

    private static void VisitorThanksPage(TourPage p)
    {
        var comp = LivingWorldComponent.Instance;
        var map = Neighbourhood.Home;
        var life = comp.activeSettlements.First(t => t.Active && t.captiveNews == CaptiveNews.None
            && !t.Settlement.Faction.HostileTo(Faction.OfPlayer) && !t.Settlement.Faction.IsPlayer);
        var town = life.Settlement;
        var faction = town.Faction;
        var settings = LivingWorldMod.Stored;
        var old = (life.lw_thankedDeed, settings.showVisitorRecalls);
        p.Undo(() => (life.lw_thankedDeed, settings.showVisitorRecalls) = old);
        settings.showVisitorRecalls = true;
        var visitor = TestPeople.New(faction.def.basicMemberKind ?? faction.RandomPawnKind(), faction);
        Lord lord = null;
        p.Undo(() => DiscardStagedVisitor(comp, map, lord, visitor));
        var cell = CellFinder.RandomClosewalkCellNear(map.Center, map, 8);
        GenSpawn.Spawn(visitor, cell, map);
        lord = LordMaker.MakeNewLord(faction, new LordJob_VisitColony(faction, cell), map, new List<Pawn> { visitor });
        var ctx = new IncidentContext { id = int.MaxValue, kind = ContextKind.Visit, lordId = lord.loadID,
            originId = town.ID, factionId = faction.loadID };
        var deed = new ChronicleEntry { id = ctx.id - 1, def = LWChronicleDefOf.LW_SicknessOver, worldObjectId = town.ID,
            factionA = Faction.OfPlayer.loadID, factionB = faction.loadID, ticksAbs = SimClock.TicksAbs };
        p.Undo(() => comp.chronicle.entries.Remove(deed));
        comp.chronicle.entries.Add(deed);
        SaveMapView(p);
        CameraJumper.TryHideWorld();
        CameraJumper.TryJump(visitor, CameraJumper.MovementMode.Cut);
        NoticePage(p, () => VisitorStories.Thank(comp, ctx));
        p.Need("LW_Thanks_Medicine".Translate(visitor.LabelShort.Named("TELLER"), town.Label.Named("HOME")).Resolve());
    }
}
