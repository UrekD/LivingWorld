using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace LivingWorld;

/// <summary>One thing that happened at a town, from the Chronicle or, once that let go of it, from the legend records.</summary>
internal sealed class TownEvent
{
    internal long ticks;
    internal int year;
    internal string defName, text;
    /// <summary>Who razed it, by the name in the legend record; null for a chronicle entry.</summary>
    internal string razedBy;
    internal int factionA = -1, factionB = -1;
    internal bool player;
    /// <summary>False: only a legend record still tells of it, and that knows the day but not the hour.</summary>
    internal bool chronicled;
}

/// <summary>What the mod knows of one town, standing or in ruins, read once from the records kept anyway (no Rand, nothing
/// written, nothing saved). <see cref="TownTale"/> puts it into words.</summary>
internal sealed class TownStory
{
    internal PlanetTile tile;
    private Vector2 longLat;
    /// <summary>The town's name now, for a ruin or a town under a colony of yours the last one it had; null when nobody wrote it down.</summary>
    internal string name;
    /// <summary>The names older entries call it by (renamed, or rebuilt under another name).</summary>
    internal readonly List<string> olderNames = new();
    internal Settlement town;
    /// <summary>The town's simulated life; null for a ruin, a colony of the player or a town the simulation leaves alone.</summary>
    internal CompSettlementLife life;
    /// <summary>Whose it was at first, not always the holder just before this one; null when it never changed hands or went home again.</summary>
    internal Faction formerHolder;
    /// <summary>Oldest first.</summary>
    internal List<TownEvent> events = new();
    internal readonly List<Figure> figures = new();
    /// <summary>The colony's living members who came from here, in the order they joined.</summary>
    internal readonly List<Pawn> colonists = new();

    internal bool Ruin => town == null;
    internal string Name => name ?? "LW_TownStory_Nameless".Translate().Resolve();

    /// <summary>The story of the place on this tile; null when no town stands there and nobody tells of one.</summary>
    internal static TownStory Read(LivingWorldComponent comp, PlanetTile tile)
    {
        PlanetLayer layer = Territory.LayerOf(tile);
        if (comp?.chronicle?.entries == null || layer == null || Find.WorldObjects == null) return null;
        // Tiles are compared by hand: an entry's planet layer may be gone, and PlanetTile's own equality looks it up.
        bool Here(PlanetTile t) => t.tileId == tile.tileId && Territory.LayerOf(t) == layer;

        var story = new TownStory
        {
            tile = tile,
            longLat = Find.WorldGrid.LongLatOf(tile),
            town = Find.WorldObjects.Settlements.FirstOrDefault(s => Here(s.Tile) && !EmpireCompat.IsForeignManagedColony(s)),
        };
        // A rebuilt town is a new world object: its people and those of the town before it carry different ids.
        var homes = new HashSet<int>();
        if (story.town != null)
        {
            homes.Add(story.town.ID);
            if (story.town.GetComponent<CompSettlementLife>() is { Active: true } life)
            {
                story.life = life;
                if (life.Occupied) story.formerHolder = comp.FactionById(life.originalFactionId);
            }
        }

        var names = new List<(long ticks, string name)>();
        foreach (ChronicleEntry e in comp.chronicle.entries)
        {
            if (e == null || !Here(e.tile) || string.IsNullOrWhiteSpace(e.text)) continue;
            story.events.Add(new TownEvent
            {
                ticks = e.ticksAbs, year = GenDate.Year(e.ticksAbs, story.longLat.x), defName = e.defName, text = e.text,
                factionA = e.factionA, factionB = e.factionB, player = e.involvesPlayer, chronicled = true,
            });
            if (e.placeName.NullOrEmpty()) continue;
            names.Add((e.ticksAbs, e.placeName));
            if (e.worldObjectId >= 0) homes.Add(e.worldObjectId);
        }
        if (layer.IsRootSurface) story.AddLegends(comp, names);
        if (story.Ruin && story.events.Count == 0) return null;
        // A town within reach knows of the end of your colony (Story/ColonyEnds.cs): from the kept record, so the chronicle's entry at the colony's tile is not needed.
        foreach (ColonyEnd end in ColonyEnds.Near(comp, tile))
        {
            long ticks = LegendsExport.SimToAbs(end.ticks);
            story.events.Add(new TownEvent
            {
                ticks = ticks, year = GenDate.Year(ticks, story.longLat.x), defName = "LW_ColonyFell", text = ColonyEnds.Text(end),
                factionA = Faction.OfPlayerSilentFail?.loadID ?? -1, factionB = end.byFactionId, player = true, chronicled = true,
            });
        }
        story.events = story.events.OrderBy(e => e.ticks).ToList();
        List<string> called = names.OrderByDescending(n => n.ticks).Select(n => n.name).Distinct().Reverse().ToList();
        string label = story.town?.Label;
        // The tales of a tile you settled are about the town before your colony, which has a name of its own.
        bool yours = story.town?.Faction is { IsPlayer: true };
        story.name = label == null || yours ? called.LastOrDefault(n => n != label) ?? label : label;
        story.olderNames.AddRange(called.Where(n => n != story.name && n != label));

        foreach (Figure f in comp.figures)
            if (f != null && !f.name.NullOrEmpty() && homes.Contains(f.homeId)) story.figures.Add(f);
        foreach (PawnRoot r in comp.roots)
            if (r?.pawn is { Dead: false } p && p.Faction == Faction.OfPlayer && homes.Contains(r.settlementId)) story.colonists.Add(p);
        return story;
    }

    /// <summary>The razings and risings the legend records keep after the Chronicle has dropped its own entries.</summary>
    private void AddLegends(LivingWorldComponent comp, List<(long ticks, string name)> names)
    {
        List<TownEvent> told = events.ToList();
        foreach (LegendRecord r in comp.legends)
        {
            if (r == null || r.tile != tile.tileId || r.kind is not (LegendKind.Ruin or LegendKind.Rise)) continue;
            long ticks = (r.year - 5500L) * GenDate.TicksPerYear + (long)r.day * GenDate.TicksPerDay;
            // Taken even from a record the chronicle tells of as well: its entry of a town you destroyed has no place name.
            if (!r.place.NullOrEmpty()) names.Add((ticks, r.place));
            bool ruin = r.kind == LegendKind.Ruin, arrival = r.detail == "arrival";
            if (told.Exists(e => Math.Abs(e.ticks - ticks) <= 2 * GenDate.TicksPerDay && (ruin
                    ? e.defName is "LW_SettlementRazed" or "LW_PlayerDestroyedSettlement" or "LW_TownSilent"
                    : e.defName is "LW_Rebellion" or "LW_FactionRestored" or "LW_NewPeopleArrive"))) continue;
            string unknown = "LW_Profile_Unknown".Translate().Resolve();
            string place = !r.place.NullOrEmpty() ? r.place : names.Count > 0 ? names[^1].name : "LW_TownStory_Nameless".Translate().Resolve();
            bool home = ruin && LegendRecords.IsHome(r);
            events.Add(new TownEvent
            {
                ticks = ticks, year = r.year, factionA = ruin ? r.factionB : r.factionA, factionB = ruin ? r.factionA : r.factionB,
                razedBy = ruin ? r.nameB : null, player = home,
                defName = r.Silent ? "LW_TownSilent" : ruin ? "LW_SettlementRazed" : arrival ? "LW_NewPeopleArrive" : "LW_Rebellion",
                text = r.Silent ? "LW_Silent_Place".Translate(place.Named("TOWN")).Resolve() : home ? HomeFell(r, place, r.nameB ?? unknown) : ruin
                    ? LWChronicleDefOf.LW_SettlementRazed.text.Formatted((r.nameB ?? unknown).Named("ATTACKER"), place.Named("SETTLEMENT"), (r.nameA ?? unknown).Named("DEFENDER")).Resolve()
                    : (arrival ? "LW_TownStory_Arrived" : "LW_TownStory_Rose").Translate(r.nameA ?? unknown).Resolve(),
            });
        }
    }

    /// <summary>The end of the player's own home without its year: the page puts the year before every line.</summary>
    private static string HomeFell(LegendRecord r, string place, string by) =>
        (r.detail == nameof(FallCause.Abandoned) ? "LW_TownStory_HomeLeft" : "LW_TownStory_HomeRazed").Translate(place.Named("PLACE"), by.Named("BY")).Resolve();

    private bool Recent(long ticks) => SimClock.TicksAbs - ticks < GenDate.TicksPerYear;

    /// <summary>"5481", within the last year "3rd of Jugust, 5502": nobody remembers the day of an old siege.</summary>
    internal string When(long ticks) =>
        Recent(ticks) ? GenDate.DateFullStringAt(ticks, longLat) : GenDate.Year(ticks, longLat.x).ToString();

    internal string When(TownEvent e) => e.chronicled ? When(e.ticks) : e.year.ToString();

    /// <summary>The same after "since": "5481", "the 3rd of Jugust, 5502".</summary>
    internal string Since(long ticks) => Recent(ticks) ? "LW_TownStory_TheDay".Translate(When(ticks)).Resolve() : When(ticks);

    /// <summary>The same inside a sentence: "in 5481", "on the 3rd of Jugust, 5502".</summary>
    internal string At(long ticks) => (Recent(ticks) ? "LW_TownStory_OnDay" : "LW_TownStory_InYear").Translate(When(ticks)).Resolve();

    internal string At(TownEvent e) => e.chronicled ? At(e.ticks) : "LW_TownStory_InYear".Translate(e.year.ToString()).Resolve();
}
