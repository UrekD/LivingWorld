using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace LivingWorld.Testing;

public static partial class UiTour
{
    private static void AddThreatPages()
    {
        Recent("threat-letter", p =>
        {
            var (life, r) = Threatened(p, TownThreatPhase.Warning);
            Settlement town = life.Settlement;
            (string label, string text) = ThreatNews.Letter(r, town, ThreatNews.Reason(town) ?? throw new InvalidOperationException("the town is no concern of the colony"));
            LetterPage(p, LetterMaker.MakeLetter(label, text, LetterDefOf.NegativeEvent, town, town.Faction));
        });
        Recent("threat-mark", p =>
        {
            var (life, _) = Threatened(p, TownThreatPhase.Warning);
            InspectWorld(p, life.Settlement);
            p.Need(life.CompInspectStringExtra().Split('\n')[0], ThreatNews.TownLine(life));
            p.Verify = () => p.Require(RelationMarks.ThreatMarks == 1, $"{RelationMarks.ThreatMarks} marks on the world map, not 1");
        });
        Recent("threat-region", p =>
        {
            var (life, r) = Threatened(p, TownThreatPhase.Fight);
            int now = GenTicks.TicksGame;
            p.Need(ThreatNews.Headline(r, life.Settlement), ThreatNews.State(r, now), " · " + ThreatNews.Strength(r, life, now));
            var region = ChronicleShot<Page_Region>(p);
            p.Verify = () => p.Require(region.matters.Count(m => m.kind == MatterKind.Threat && m.sortId == r.id) == 1, "the threat has no row of its own");
        });
        Recent("threat-town", p =>
        {
            var (life, _) = Threatened(p, TownThreatPhase.Fight);
            InspectWorld(p, life.Settlement, tab: true);
            p.Need(ThreatNews.TownLine(life));
        });
        Recent("settings-threats-often", p => OftenPage(p, on: true));
        Recent("settings-threats-off", p => OftenPage(p, on: false));
    }

    /// <summary>The switch of the attacks with its slider at 4x: in use, and greyed out.</summary>
    private static void OftenPage(TourPage p, bool on)
    {
        var mod = LoadedModManager.GetMod<LivingWorldMod>();
        LivingWorldSettings s = LivingWorldMod.Stored;
        (bool threats, float often) = (s.townThreats, s.townThreatFrequency);
        p.Undo(() => (s.townThreats, s.townThreatFrequency) = (threats, often));
        foreach (string field in new[] { "settingsSearch", "settingsScroll", "settingsHeight" })
        {
            var slot = Traverse.Create(mod).Field(field);
            object old = slot.GetValue();
            p.Undo(() => slot.SetValue(old));
        }
        (s.townThreats, s.townThreatFrequency) = (on, 4f);
        Traverse.Create(mod).Field("settingsSearch").SetValue("infestation");
        Traverse.Create(mod).Field("settingsScroll").SetValue(Vector2.zero);
        p.Open(new PreviewSettings(mod));
        p.Need("LW_Settings_TownThreats".Translate().Resolve(), "LW_Settings_TownThreatsFrequency".Translate("4").Resolve());
    }

    /// <summary>A friend's town near home with mad animals before it or already in it, the only threat there is. The game stands still, so nobody is told and nothing is lost.</summary>
    private static (CompSettlementLife town, TownThreat threat) Threatened(TourPage p, TownThreatPhase phase)
    {
        var comp = LivingWorldComponent.Instance;
        Map home = Neighbourhood.Home ?? throw new InvalidOperationException("no colony on the surface");
        CompSettlementLife life = comp.activeSettlements.Where(s => s.Active && s.Settlement.Tile.Layer == home.Tile.Layer && !s.Settlement.Faction.HostileTo(Faction.OfPlayer) && !Sickness.Shut(s))
            .OrderBy(s => Find.WorldGrid.ApproxDistanceInTiles(home.Tile, s.Settlement.Tile)).ThenBy(s => s.Settlement.ID).FirstOrDefault() ?? throw new InvalidOperationException("no town can be a friend's");
        Relate(p, life.Settlement.Faction, 60);
        LivingWorldSettings set = LivingWorldMod.Stored;
        (bool on, float range, float garrison, List<TownThreat> open) = (set.townThreats, Tuning.T.threatNearRange, life.garrison, comp.lw_townThreats);
        p.Undo(() => (set.townThreats, Tuning.T.threatNearRange, life.garrison, comp.lw_townThreats) = (on, range, garrison, open));
        set.townThreats = true;
        Tuning.T.threatNearRange = Math.Max(range, Find.WorldGrid.ApproxDistanceInTiles(home.Tile, life.Settlement.Tile) + 1f);
        life.garrison = 0.9f * TownMaps.GarrisonGoal(life);
        const int hour = GenDate.TicksPerHour;
        int start = GenTicks.TicksGame - (phase == TownThreatPhase.Warning ? 4 : 30) * hour;
        var r = new TownThreat
        {
            id = comp.NextId(), townId = life.parent.ID, kind = TownThreatKind.Manhunters, phase = phase,
            animal = (DefDatabase<PawnKindDef>.GetNamedSilentFail("Warg") ?? DefDatabase<PawnKindDef>.AllDefsListForReading.First(k => k.RaceProps?.Animal == true)).defName,
            startTick = start, fightTick = start + 24 * hour, endTick = start + 48 * hour,
        };
        if (phase == TownThreatPhase.Fight)
        {
            r.garrison = life.garrison;
            (r.attack, r.defence) = TownThreats.Sides(TownMaps.GarrisonGoal(life), r.garrison, life.Tier.fortification, 0.9f, 1.1f);
            r.loseGarrison = r.garrison * Tuning.T.threatWonGarrison * r.attack / r.defence;
        }
        comp.lw_townThreats = [r];
        return (life, r);
    }
}
