using System.Collections.Generic;
using System.Linq;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace LivingWorld.Testing;

/// <summary>Where people are from (UI/PawnInspect.cs) and what "war at home" means (People/VisitorStories.cs), on one real town with a chronicle and
/// wars of the case's own.</summary>
public static partial class PrisonerChecks
{
    private static void HomeExpect(bool ok, string what)
    {
        if (!ok) problems.Add("homes: " + what);
    }

    private static CompSettlementLife EnemyOf(LivingWorldComponent comp, Settlement town) => comp.activeSettlements.FirstOrDefault(s =>
        s.Active && s.Settlement.Tile.Layer == town.Tile.Layer && s.Settlement.Faction != town.Faction && s.Settlement.Faction.HostileTo(town.Faction));

    private static void HomeChecks(LivingWorldComponent comp, Map map, Faction foe)
    {
        CompSettlementLife life = comp.activeSettlements.FirstOrDefault(s => s.Active && !s.Settlement.HasMap && !s.Settlement.Faction.def.permanentEnemy
            && !WorldParty.All.Any(p => p.destinationId == s.Settlement.ID) && EnemyOf(comp, s.Settlement) != null);
        if (life == null)
        {
            FixtureSkip("homes", "no quiet town with an enemy");
            return;
        }
        var world = (comp.chronicle, comp.wars);
        var town = (life.captiveNews, life.hunger, life.famineDays, life.prosperity, life.fairUntilTicks, life.hookedTold, life.lastFightTicks);
        try
        {
            (comp.chronicle, comp.wars) = (new ChronicleLog(), new List<War>());
            (life.captiveNews, life.hunger, life.famineDays, life.prosperity, life.fairUntilTicks, life.hookedTold, life.lastFightTicks) =
                (CaptiveNews.None, 0f, 0, 0.5f, -1, DrugStage.None, FactionState.Never);
            ColonistHome(comp, map, life);
            CaptiveHome(comp, map, foe);
            WarAtHome(comp, life);
        }
        finally
        {
            (comp.chronicle, comp.wars) = world;
            comp.chronicle.Revision++;
            (life.captiveNews, life.hunger, life.famineDays, life.prosperity, life.fairUntilTicks, life.hookedTold, life.lastFightTicks) = town;
        }
    }

    private static string FromLine(string town, Faction people) => "LW_Inspect_From".Translate(town, people.Name).Resolve();

    private static int Times(string text, string part) => (text ?? "").Split(new[] { part }, System.StringSplitOptions.None).Length - 1;

    private static void ColonistHome(LivingWorldComponent comp, Map map, CompSettlementLife life)
    {
        Settlement town = life.Settlement;
        Faction owner = town.Faction, other = EnemyOf(comp, town).Settlement.Faction;
        string from = FromLine(town.Label, owner);
        Pawn p = TestPeople.New(PawnKindDefOf.Colonist, Faction.OfPlayer);
        var root = new PawnRoot { pawn = p, settlementId = town.ID, settlementName = "Ashford", factionId = owner.loadID };
        void Shows(string line, string what) => HomeExpect(PawnInspect.ExtraLines(p) == line, $"{what}: '{PawnInspect.ExtraLines(p)}', expected '{line ?? "nothing"}'");
        try
        {
            GenSpawn.Spawn(p, CellFinder.RandomClosewalkCellNear(map.Center, map, 10), map);
            Shows(null, "a colonist without a recorded home");
            comp.roots.Add(root);
            Shows(from, "a colonist from a town that stands");
            HomeExpect(Times(p.GetInspectString(), from) == 1, "the inspect pane does not name the home once: " + p.GetInspectString());

            var plague = new ChronicleEntry { id = 1, defName = "LW_Plague", text = "PLAGUE.", ticksAbs = SimClock.TicksAbs - 14 * GenDate.TicksPerDay, tile = town.Tile, worldObjectId = town.ID };
            comp.chronicle.entries.Add(plague);
            Shows(from + " · " + "LW_Inspect_Home_Plague".Translate().Resolve(), "a plague two weeks ago");
            int searches = comp.chronicle.PlagueSearches;
            HomeExpect(!comp.chronicle.RecentPlague(town.ID, SimClock.TicksAbs + 2 * GenDate.TicksPerDay)
                && searches == comp.chronicle.PlagueSearches, "plague expiry required a second news search");
            plague.ticksAbs -= 2 * GenDate.TicksPerDay;
            comp.chronicle.Revision++;
            Shows(from, "a plague of 16 days ago");
            comp.chronicle.entries.Clear();
            life.hookedTold = DrugStage.Epidemic;
            Shows(DrugTrade.On ? from + " · " + "LW_Inspect_Story_Hooked".Translate().Resolve() : from, "a town on drugs");
            life.hookedTold = DrugStage.None;

            root.factionId = other.loadID;
            Shows(FromLine(town.Label, other) + " · " + "LW_Inspect_Home_Held".Translate(owner.Name).Resolve(), "a town others hold now");
            (root.factionId, root.settlementId) = (owner.loadID, int.MaxValue);
            string fallen = FromLine("Ashford", owner) + " · " + "LW_Inspect_Home_Fallen".Translate().Resolve();
            Shows(fallen, "a town that is gone");
            int builds = LivingWorldComponent.ObjectIndexBuilds, tick = Find.TickManager.TicksGame;
            try
            {
                Find.TickManager.DebugSetTicksGame(tick + 1);
                Shows(fallen, "a fallen town on the next tick");
                HomeExpect(builds == LivingWorldComponent.ObjectIndexBuilds, "a fallen town rebuilt the object index");
                LostHome(town);
            }
            finally { Find.TickManager.DebugSetTicksGame(tick); }
        }
        finally
        {
            comp.roots.Remove(root);
            p.Destroy();
        }
    }

    // A home that is gone is asked for hour after hour for everyone from there: the index is built anew for it once.
    private static void LostHome(Settlement town)
    {
        const int gone = int.MaxValue - 1, ticks = 20;
        void NextTick() => Find.TickManager.DebugSetTicksGame(Find.TickManager.TicksGame + 1);
        int builds = LivingWorldComponent.ObjectIndexBuilds, wrong = 0;
        for (int i = 0; i < ticks; i++)
        {
            NextTick();
            if (LivingWorldComponent.WorldObjectById(gone) != null) wrong++;
            if (LivingWorldComponent.WorldObjectById(town.ID) != town) wrong++;
        }
        builds = LivingWorldComponent.ObjectIndexBuilds - builds;
        Log.Message($"[LivingWorld:test] homes: a lost home asked for on {ticks} ticks: {builds} index builds, {wrong} wrong answers");
        HomeExpect(wrong == 0, $"{wrong} wrong answers about a lost home");
        HomeExpect(builds <= 1, $"a lost home rebuilt the object index {builds} times in {ticks} ticks");

        // An id that was missed is found as soon as its object stands in the world, and missed again once it left.
        WorldObject ruin = WorldObjectMaker.MakeWorldObject(WorldObjectDefOf.DestroyedSettlement);
        ruin.Tile = town.Tile;
        NextTick();
        HomeExpect(LivingWorldComponent.WorldObjectById(ruin.ID) == null, "an object was found before it was in the world");
        Find.WorldObjects.Add(ruin);
        try { HomeExpect(LivingWorldComponent.WorldObjectById(ruin.ID) == ruin, "an object missed before is not found once it is in the world"); }
        finally { ruin.Destroy(); }
        HomeExpect(LivingWorldComponent.WorldObjectById(ruin.ID) == null, "an object that left the world is still found");
    }

    private static void CaptiveHome(LivingWorldComponent comp, Map map, Faction foe)
    {
        Pawn p = Capture(foe, map);
        PrisonerRecord r = Prisoners.RecordOf(p);
        try
        {
            HomeExpect(r != null, "the captive has no record");
            if (r == null) return;
            string from = FromLine(LivingWorldComponent.WorldObjectById(r.homeId)?.Label ?? r.homeName, foe);
            string lines = PawnInspect.ExtraLines(p);
            HomeExpect(Times(lines, from) == 1, $"a prisoner's pane does not name the home once: '{lines}'");
            // A known person's home was shown before: it must not stand there twice.
            var known = new Figure { id = -1, pawn = p, visits = 2, factionId = foe.loadID, role = FigureRole.Merchant, homeId = r.homeId, homeName = r.homeName };
            comp.figures.Add(known);
            try { lines = PawnInspect.ExtraLines(p); }
            finally { comp.figures.Remove(known); }
            HomeExpect(Times(lines, from) == 1 && lines.Contains(known.RoleLabel, System.StringComparison.OrdinalIgnoreCase), $"a known prisoner's pane is wrong: '{lines}'");
        }
        finally
        {
            comp.prisoners.Remove(r);
            p.Destroy();
        }
    }

    private static void WarAtHome(LivingWorldComponent comp, CompSettlementLife life)
    {
        Settlement town = life.Settlement, from = EnemyOf(comp, town).Settlement;
        void Tells(HomeStory story, string what) => HomeExpect(VisitorStories.StoryOf(comp, town) == story, $"{what} is told as {VisitorStories.StoryOf(comp, town)}, expected {story}");
        Tells(HomeStory.None, "peace");
        comp.wars.Add(new War { id = -1, factionA = town.Faction.loadID, factionB = from.Faction.loadID, nameA = town.Faction.Name, nameB = from.Faction.Name, startTicks = SimClock.Now });
        Tells(HomeStory.PeopleAtWar, "a war that is not at the town");
        life.prosperity = 0.9f;
        Tells(HomeStory.Thriving, "a thriving town whose people are at war");
        life.fairUntilTicks = Find.TickManager.TicksGame + GenDate.TicksPerDay;
        Tells(HomeStory.Fair, "a fair in a town whose people are at war");
        life.lastFightTicks = SimClock.Now - 14 * GenDate.TicksPerDay;
        Tells(HomeStory.War, "a battle at the town 14 days ago");
        (life.fairUntilTicks, life.prosperity) = (-1, 0.5f);
        life.lastFightTicks = SimClock.Now - 16 * GenDate.TicksPerDay;
        Tells(HomeStory.PeopleAtWar, "a battle at the town 16 days ago");
        WorldParty band = WorldParty.Launch(LWPartyDefOf.LW_WarBand, from.Faction, from, town);
        try
        {
            Tells(HomeStory.War, "a band that marches on the town");
            int scans = comp.DestinationScans;
            Tells(HomeStory.War, "a second look at the march");
            HomeExpect(scans == comp.DestinationScans, "inspecting the same march searched every party again");
            band.Retarget(from);
            Tells(HomeStory.PeopleAtWar, "the march changed direction");
            band.Retarget(town);
            band.siegeUntilTick = Find.TickManager.TicksGame + GenDate.TicksPerDay;
            Tells(HomeStory.War, "a siege of the town");
            band.siegeUntilTick = -1;
            band.phase = PartyPhase.Returning;
            Tells(HomeStory.PeopleAtWar, "a band on its way home");
        }
        finally
        {
            if (!band.Destroyed) band.Disband();
        }
        HomeExpect("LW_Inspect_Story_PeopleAtWar".CanTranslate() && "LW_KnownVoices_StoryPeopleAtWar".CanTranslate(), "the people's war has no words in the pane or the report");
    }
}
