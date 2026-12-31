using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace LivingWorld.Testing;

internal static class DeedPlaceChecks
{
    internal static void Register()
    {
        string[] before = { "deed places: skipped before save" }, after = { "deed places: skipped after reload" };
        AutoTest.BeforeSave.Add(() => before = Check("before save"));
        AutoTest.AfterReload.Add(() => after = Check("after reload"));
        AutoTest.Checks.Add(() => before.Concat(after));
    }

    internal static ChronicleEntry Entry(int id, string def, Settlement town, string text, PlanetTile? tile = null,
        int? townId = null, bool player = true) => new()
    {
        id = id, defName = def, worldObjectId = townId ?? town?.ID ?? -1, tile = tile ?? town?.Tile ?? PlanetTile.Invalid,
        ticksAbs = SimClock.TicksAbs, text = text, involvesPlayer = player
    };

    internal static (ulong, string) RandomStamp() =>
        (Traverse.Create(typeof(Rand)).Property("StateCompressed").GetValue<ulong>(),
            string.Join(",", AccessTools.StaticFieldRefAccess<Stack<ulong>>(typeof(Rand), "stateStack")));

    private static string[] Check(string phase)
    {
        var bad = new List<string>();
        void Expect(bool ok, string message) { if (!ok) bad.Add($"deed places {phase}: {message}"); }
        LivingWorldComponent comp = TraceContext.Live;
        PlanetLayer surface = comp?.world.grid?.Surface;
        var towns = comp?.world.worldObjects?.Settlements.Where(t => !t.HasMap && t.Faction is { IsPlayer: false }
            && t.SelectableNow && Territory.LayerOf(t.Tile) == surface && t.GetComponent<CompSettlementLife>()?.Active == true)
            .DistinctBy(t => t.Tile.tileId).Take(4).ToArray();
        if (surface == null || towns?.Length != 4 || Find.TickManager?.Paused != true)
            return new[] { $"deed places {phase}: missing paused live fixture" };

        Settlement town = towns[0], other = towns[1];
        var (site, otherTile, owner, saved) = (town.Tile, other.Tile, town.Faction, comp.chronicle);
        var selector = Find.WorldSelector;
        var restoreSelection = RoadChecks.PreserveRoadSelection(comp.world.UI);
        var log = new ChronicleLog { PendingDigest = { 15 }, FollowCandidates = { 16 } };
        string[] defs = { "LW_PlayerTookTown", "LW_ColonyRaidedTown", "LW_AidDelivered", "LW_ColonyBrokeSiege",
            "LW_ColonyDefended", "LW_ColonySavedTown", "LW_ColonyRoadJoined", "LW_RoadContractDone" };
        MainButtonDef button = DefDatabase<MainButtonDef>.GetNamed("LW_Chronicle");
        void Select(Settlement target) { selector.ClearSelection(); selector.Select(target, playSound: false); }
        void Add(params ChronicleEntry[] entries) { log.entries.AddRange(entries); log.Revision++; }
        bool LocalHas(ChronicleEntry entry) => TraceSelection.TryGet(out var selection) && WITab_LocalTraces.HasSections(selection)
            && WITab_LocalTraces.TraceRows(selection).Contains("LW_DeedPlacesLocal".Translate(entry.DateString, entry.text).Resolve())
            && selection.IsCurrent;
        IEnumerable<ChronicleEntry> LegendsEntries() => DeedPlaces.Latest().Select(place => place.entry);
        bool Shows(ChronicleEntry entry) => LegendsEntries().SingleOrDefault() == entry && LocalHas(entry);
        bool StaysOpen(ChronicleEntry entry) =>
            !Page_Legends.TryShowDeedTown(comp, log, entry) && Find.MainTabsRoot.OpenTab == button;
        object Stamp() => (RandomStamp(), comp.IdHighWater, comp.chronicle, log.Revision, comp.factionStates.Count, comp.wars.Count,
            comp.deeds.Count, selector.SingleSelectedObject, selector.SelectedLayer, selector.SelectedTile);
        try
        {
            selector.SelectedLayer = surface;
            comp.chronicle = log;
            Select(town);
            foreach (string def in defs)
            {
                var deed = Entry(10 + log.entries.Count, def, town, $"{def}: a deed at {town.Label}, with {other.Label} nearby.");
                if (def == "LW_RoadContractDone") deed.ticksAbs -= GenDate.TicksPerDay;
                Add(deed);
                Expect(Shows(deed), $"Legends and Local records did not both show {def}");
            }
            ChronicleEntry latest = log.entries[^1], previous = log.entries[^2];
            Select(other);
            Expect(!LocalHas(latest) && !LocalHas(previous), "the other named town inherited a road deed");
            int wrongLayer = comp.world.grid.PlanetLayers.Values.FirstOrDefault(layer => layer != surface)?.LayerID ?? int.MaxValue;
            var raze = Entry(23, "LW_PlayerDestroyedSettlement", null, "Razed the former town.", tile: site);
            var rebuilt = Entry(24, "LW_RuinResettled", other, "The town was rebuilt here.", tile: site);
            Add(Entry(18, "LW_AidDelivered", town, "Wrong layer.", tile: new PlanetTile(site.tileId, wrongLayer)),
                Entry(19, "LW_AidDelivered", town, "Missing town ID.", townId: int.MaxValue),
                Entry(20, "LW_AidDelivered", town, "NPC aid.", player: false),
                Entry(21, "LW_AidDelivered", town, " "), Entry(22, "LW_RulerVow", town, "Unsupported deed."), raze, rebuilt);
            Select(town);
            town.SetFaction(Faction.OfPlayer);
            object before = Stamp();
            var letters = Find.LetterStack.LettersListForReading.ToArray();
            for (int i = 0; i < 2; i++)
                Expect(Shows(latest), "warm reads lost the latest exact deed after an ownership change");
            Expect(Equals(before, Stamp()) && log.PendingDigest.SequenceEqual(new[] { 15 }) && log.FollowCandidates.SequenceEqual(new[] { 16 })
                && letters.SequenceEqual(Find.LetterStack.LettersListForReading), "reading changed simulation state or selection");

            Find.MainTabsRoot.SetCurrentTab(button, playSound: false);
            ((MainTabWindow_Chronicle)button.TabWindow).SelectPage(8);
            (town.Tile, other.Tile) = (otherTile, site);
            Expect(StaysOpen(latest) && !LegendsEntries().Any() && !LocalHas(latest), "warm navigation or reads accepted the moved town");
            Select(other);
            Expect(TraceSelection.TryGet(out var replacement) && DeedPlaces.At(replacement) == null
                && new[] { raze, rebuilt }.Select(NewsChecks.PlaceRow).All(WITab_LocalTraces.TraceRows(replacement).Contains),
                "replacement inherited a colony deed or lost its Places history");

            (town.Tile, other.Tile) = (site, otherTile);
            Add(towns.Skip(1).Select((t, i) => Entry(25 + i, "LW_AidDelivered", t, "Aid received.")).ToArray());
            Select(town);
            Expect(LegendsEntries().SequenceEqual(log.entries.TakeLast(3).Reverse()) && LocalHas(latest),
                "Legends lost its three-town cap or Local records lost the fourth town");
            log.RollbackAfter(previous.id);
            Expect(StaysOpen(latest), "rolled-back deed action closed Legends or jumped");
            Expect(Shows(previous) && !LocalHas(latest), "same-log rollback did not restore the previous deed in both views");

            comp.preparedForRemoval = true;
            Expect(!LegendsEntries().Any() && !LocalHas(previous), "warm reads accepted removal context");
            comp.preparedForRemoval = false;
            comp.chronicle = new ChronicleLog { Revision = log.Revision };
            Expect(!LegendsEntries().Any() && !LocalHas(previous) && StaysOpen(previous), "a quiet replacement log reused cached deeds or actions");
        }
        finally
        {
            Find.MainTabsRoot.EscapeCurrentTab(playSound: false);
            comp.chronicle = saved;
            comp.preparedForRemoval = false;
            town.SetFaction(owner);
            (town.Tile, other.Tile) = (site, otherTile);
            restoreSelection();
        }
        if (bad.Count == 0) Log.Message($"[LivingWorld:test] deed places {phase}: exact-town reads, cached destination and inert state passed");
        return bad.ToArray();
    }
}
