using System;
using System.Linq;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace LivingWorld.Testing;

public static partial class UiTour
{
    /// <summary>The lines of UI/Signposts.cs where the player meets them. A page with "hover" in its name holds the mouse on the thing.</summary>
    private static void AddSignpostPages()
    {
        Recent("sign-hire-hover", p =>
        {
            Faction enemy = SignpostChecks.Enemy(p.Undo);
            ChronicleShot<Page_Factions>(p);
            Page_Factions.pendingFocus = enemy.loadID;
            HoverLine(p, Signposts.Hire(enemy));
        });
        Recent("sign-reeve-hover", p =>
        {
            SettingPage(p, "LW_Settings_WorldTraffic");
            HoverLine(p, Signposts.Storyteller(Find.Storyteller.def));
        });
        Recent("sign-letters-hover", p =>
        {
            SettingPage(p, "LW_Settings_Letters");
            HoverLine(p, "LW_Sign_Letters".Translate().Resolve());
        });
        Recent("sign-gates-hover", p => GatesPage(p, Outbreak(p, true)));
        if (ModsConfig.AnomalyActive)
        {
            Recent("sign-gates-meals-hover", p =>
            {
                MealPage(p, true, tab: false);
                GatesPage(p, AgencyChecks.TradeMemoryFixture.FindTown());
            });
            Recent("sign-warn", WarnPage);
        }
        Recent("sign-family", p =>
        {
            var (child, _) = SignpostChecks.Parent(p.Undo);
            var selection = Find.Selector.SelectedObjects.ToList();
            p.Undo(() =>
            {
                Find.Selector.ClearSelection();
                foreach (object obj in selection) Find.Selector.Select(obj, false);
            });
            SaveMapView(p);
            CameraJumper.TryHideWorld();
            CameraJumper.TryJumpAndSelect(child, CameraJumper.MovementMode.Cut);
            p.Watch = w => w is MainTabWindow_Inspect;
            NeedLine(p, Signposts.Family(child));
        });
        Recent("sign-free", p =>
        {
            RansomPage(p, TakenTold.Price);
            TakenRecord r = LivingWorldComponent.Instance.lw_taken[0];
            NeedLine(p, Signposts.Free(r.pawn, Find.WorldObjects.Settlements.First(s => s.ID == r.townId)));
        });
        Recent("sign-feud", p =>
        {
            Figure avenger = SignpostChecks.Avenger(p.Undo);
            ChronicleShot<Page_Region>(p);
            NeedLine(p, Signposts.Feud(LivingWorldComponent.Instance.FactionById(avenger.factionId)));
        });
        Recent("sign-rising-hover", p =>
        {
            var fixture = new RisingChecks.Fixture();
            p.Undo(fixture.Dispose);
            InspectWorld(p, fixture.Town.Settlement, tab: true);
            HoverLine(p, Signposts.Back(fixture.Town));
        });
        Recent("sign-trade", p =>
        {
            WorldParty party = SignpostChecks.Merchants(p.Undo);
            InspectWorld(p, party);
            NeedLine(p, Signposts.Trade(party));
        });
        foreach (string name in new[] { "sign-gates-hover", "sign-gates-meals-hover", "sign-rising-hover", "sign-trade" }) DeclareSettle(name, WorldJumpSettle);
    }

    private static void NeedLine(TourPage p, string line) => p.Need(line ?? throw new InvalidOperationException("the line is not shown here"));

    /// <summary>Holds the mouse on the region whose tooltip has this line, and wants the line whole on the screen.</summary>
    private static void HoverLine(TourPage p, string line)
    {
        NeedLine(p, line);
        Func<Window, bool> under = p.Watch;
        p.Watch = w => under(w) || w is ImmediateWindow { layer: WindowLayer.Super };
        p.Undo(() =>
        {
            tooltipContains = tooltipHeld = null;
            tooltipLocked = false;
        });
        Action before = nextFrame; // the tab of a town opens a frame later
        nextFrame = () =>
        {
            before?.Invoke();
            tooltipTip = tooltipPointer = tooltipOther = null;
            tooltipContains = tooltipHeld = line;
            tooltipLocked = true; // the line is on one region only, and it is what has to be read
            tooltipHovered = tooltipPainted = tooltipRegistered = 0;
            tooltipArmedAt = Time.realtimeSinceStartup;
            nextFrame = AwaitTooltip;
        };
    }

    private static void GatesPage(TourPage p, CompSettlementLife town)
    {
        InspectWorld(p, town.Settlement);
        Near(p);
        string line = Signposts.Gates(town) ?? throw new InvalidOperationException("the gates are open");
        HoverLine(p, line);
    }

    /// <summary>Both texts of the message about infected meals: the one for this colony as it is sent, and the other.</summary>
    private static void WarnPage(TourPage p)
    {
        MealPage(p, false, tab: false); // in the smallest window the tab reaches up to the messages
        CompSettlementLife s = AgencyChecks.TradeMemoryFixture.FindTown();
        bool told = s.greyNotified;
        p.Undo(() => s.greyNotified = told);
        s.greyNotified = false;
        Func<Window, bool> pane = p.Watch;
        NoticePage(p, () =>
        {
            GreyOutbreak.NotifyKnown(s);
            MessageLines.Send("LW_Grey_KnownFar".Translate(s.Settlement.Label.Named("TOWN")).Resolve(), s.Settlement, MessageTypeDefOf.NegativeEvent);
        });
        Func<Window, bool> messages = p.Watch;
        p.Watch = w => pane(w) || messages(w);
    }
}
