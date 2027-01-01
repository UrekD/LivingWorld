using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace LivingWorld;

/// <summary>The lines that say where a thing can be done, in the places a player already looks. Each is null unless it can be done now.</summary>
internal static class Signposts
{
    private const float KeepSeconds = 2f;

    /// <summary>The last answer of a line that is dear to work out and is asked for every frame.</summary>
    private sealed class Kept
    {
        private LivingWorldComponent comp;
        private int id;
        private float until;
        private string line;

        internal string For(int key, Func<string> build)
        {
            float now = Time.realtimeSinceStartup;
            if (comp == LivingWorldComponent.Instance && id == key && now < until) return line;
            line = build();
            (comp, id, until) = (LivingWorldComponent.Instance, key, now + KeepSeconds);
            return line;
        }
    }

    private static readonly Kept hire = new(), family = new(), rising = new();

    private static string Under(string text, string line) => line == null ? text : text + "\n\n" + line;

    /// <summary>The tooltip of a faction's relations on the Factions page.</summary>
    internal static void RelationTip(Rect rect, string text, Faction f) =>
        TooltipHandler.TipRegion(rect, new TipSignal(() => Under(text, hire.For(f.loadID, () => Hire(f))), 0x4c571510 ^ f.loadID));

    /// <summary>The tooltip of a town's garrison and unrest.</summary>
    internal static void UnrestTip(Rect rect, string text, CompSettlementLife s) =>
        TooltipHandler.TipRegion(rect, new TipSignal(() => Under(text, rising.For(s.parent.ID, () => Back(s))), 0x4c571511 ^ s.parent.ID));

    /// <summary>The nearest town of these enemies that somebody would march on for the colony, at the lowest price.</summary>
    internal static string Hire(Faction f)
    {
        LivingWorldComponent comp = LivingWorldComponent.Instance;
        if (comp?.ExistingStateFor(f) is not { } fs || !f.HostileTo(Faction.OfPlayer) || HiredBands.WhyOff() != null
            || PlayerDiplomacy.DeskHome() is not { } home) return null;
        foreach (Settlement town in fs.settlements.Where(s => s?.Active == true && s.Settlement.Faction == f && s.Settlement.Tile.Layer == home.Tile.Layer)
            .Select(s => s.Settlement).OrderBy(t => Find.WorldGrid.ApproxDistanceInTiles(home.Tile, t.Tile)).ThenBy(t => t.ID))
        {
            List<HireOffer> open = HiredBands.OffersAgainst(town).FindAll(o => o.cannot == null);
            if (open.Count > 0)
                return "LW_Sign_Hire".Translate(town.Label.Named("TOWN"), open.Min(o => o.price).Named("PRICE")).Resolve();
        }
        return null;
    }

    /// <summary>The tooltip of the traffic setting: The Reeve, while another storyteller runs a game that they could.</summary>
    internal static string TrafficTip() => Under("LW_Settings_WorldTrafficDesc".Translate().Resolve(), Storyteller(Find.Storyteller?.def));

    internal static string Storyteller(StorytellerDef now) =>
        Current.ProgramState == ProgramState.Playing && now != null && !Reeve.Is(now)
        && Reeve.OwnsCommerce(Reeve.Def, LivingWorldComponent.Instance, SimClock.InHistory, LivingWorldStartup.SimulationReady && !WorldHistory.Failed)
            ? "LW_Sign_Reeve".Translate().Resolve() : null;

    /// <summary>What the white bar on a town means.</summary>
    internal static string Gates(CompSettlementLife s)
    {
        if (!Sickness.Shut(s)) return null;
        bool ban = GreyOutbreak.Banned(s);
        string line = (Sickness.Outbreak(s) ? "LW_Sign_ShutOutbreak" : ban ? "LW_Sign_ShutPlagueBan" : "LW_Sign_ShutPlague").Translate(
            s.Settlement.Label.Named("TOWN"), CountLabel.Days(Mathf.CeilToInt(Sickness.OpensIn(s) / (float)GenDate.TicksPerDay)).Named("DAYS")).Resolve();
        return ban ? line + "\n" + GreyOutbreak.BanLine(s) : line;
    }

    internal static string FamilyKept(Pawn p) => family.For(p.thingIDNumber, () => Family(p));

    /// <summary>A parent of this colonist who can be invited now.</summary>
    internal static string Family(Pawn p)
    {
        LivingWorldComponent comp = LivingWorldComponent.Instance;
        if (comp == null || !Invitations.Ready) return null;
        foreach (Figure f in comp.figures)
            if (f.role == FigureRole.Kin && f.status == FigureStatus.Active && f.kinOfId == p.thingIDNumber
                && Invitations.CannotInvite(f, null, out _) == InviteBlock.None && LivingWorldComponent.InspectObjectById(f.homeId) is Settlement town)
                return "LW_Sign_Family".Translate(town.Label.Named("TOWN"), f.name.Named("NAME")).Resolve();
        return null;
    }

    /// <summary>The way to a captive that costs no silver. Shut gates have a line of their own in the letter.</summary>
    internal static string Free(Pawn captive, Settlement town) =>
        Hostages.EntryAllowed && town.Spawned && town.Faction.HostileTo(Faction.OfPlayer) && !Sickness.Shut(town.GetComponent<CompSettlementLife>())
            ? "LW_Sign_Free".Translate(town.Label.Named("TOWN"), captive.Named("PAWN")).Resolve() : null;

    /// <summary>Where the people of a sworn avenger take silver for the dead.</summary>
    internal static string Feud(Faction f) => f != null && PlayerDiplomacy.CannotSend(f) == null && Feuds.HasOpenFeud(f)
        ? "LW_Sign_Feud".Translate(f.Name.Named("FACTION")).Resolve() : null;

    /// <summary>The rising the founders of an occupied town would take silver for, as the envoy screen offers it.</summary>
    internal static string Back(CompSettlementLife s)
    {
        LivingWorldComponent comp = LivingWorldComponent.Instance;
        if (comp == null || !s.Occupied || comp.FactionById(s.originalFactionId) is not { } founders || PlayerDiplomacy.CannotSend(founders) != null) return null;
        Map home = PlayerDiplomacy.DeskHome();
        if (PlayerDiplomacy.Destination(founders, home, comp.ExistingStateFor(founders), preview: true) is not { } seat) return null;
        int travel = CaravanArrivalTimeEstimator.EstimatedTicksToArrive(home.Tile, seat.Tile, null);
        return Rising.OfferFor(comp, founders, s, travel) is { Refusal: null } offer
            ? "LW_Sign_Rising".Translate(offer.Price.Named("PRICE"), founders.Name.Named("FOUNDERS")).Resolve() : null;
    }

    internal static string Trade(WorldParty party) => party.CanTradeNow ? "LW_Sign_Trade".Translate().Resolve() : null;
}
