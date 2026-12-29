using System.Collections.Generic;
using System.Linq;
using RimWorld;
using RimWorld.Planet;
using Verse;
using Verse.AI.Group;

namespace LivingWorld.Testing;

internal static partial class SilentTownChecks
{
    private static Dictionary<int, IntVec3> posts;
    private static int swarmDue, swarmRuin, walkers;
    private static EntityCodexEntryDef WalkingDead => DefDatabase<EntityCodexEntryDef>.GetNamed("Shambler");

    private static PlanetTile AtDistance(int steps)
    {
        PlanetTile start = Neighbourhood.Home.Tile, tile = start;
        var neighbours = new List<PlanetTile>();
        for (int i = 1; i <= steps; i++)
        {
            Find.WorldGrid.GetTileNeighbors(tile, neighbours);
            int next = i;
            tile = neighbours.First(t => Find.WorldGrid.TraversalDistanceBetween(start, t, maxDist: next) == next);
        }
        return tile;
    }

    private static void SwarmRange(CompSettlementLife town)
    {
        Map home = Neighbourhood.Home;
        var difficulty = Find.Storyteller.difficulty;
        var ruin = (DestroyedSettlement)WorldObjectMaker.MakeWorldObject(WorldObjectDefOf.DestroyedSettlement);
        bool seen = WalkingDead.Discovered;
        var pending = World.silentSwarms;
        Check(SilentSwarm.Target(AtDistance(8), false) == home && SilentSwarm.Target(AtDistance(9), false) == null
            && SilentSwarm.Target(AtDistance(15), true) == home && SilentSwarm.Target(AtDistance(16), true) == null,
            "wrong swarm range for plague or meals");
        ruin.Tile = AtDistance(15);
        SilentSwarm.Schedule(ruin, "Ashford", false);
        Check(pending.Count == 0, "plague reached fifteen tiles");
        SilentSwarm.Schedule(ruin, "Ashford", true);
        SilentSwarm.Schedule(ruin, "Ashford", true);
        Check(pending.Count == 1, "duplicate or missing swarm");
        int due = pending.Single().due;
        Check(due >= SimClock.Now + 3 * GenDate.TicksPerDay && due <= SimClock.Now + 8 * GenDate.TicksPerDay,
            "swarm outside days three to eight");
        SilentSwarm.Tick(World, due - 1);
        Check(pending.Count == 1, "early swarm");
        // Even with big threats on, the game vetoes them during the new wanderers' respite.
        int respite = Find.GameEnder.newWanderersCreatedTick;
        int before = home.mapPawns.SpawnedShamblers.Count;
        try
        {
            Find.GameEnder.newWanderersCreatedTick = SimClock.Now;
            var def = IncidentDefOf.ShamblerSwarm;
            Check(!def.Worker.CanFireNow(StorytellerUtility.DefaultParmsNow(def.category, home)), "missing storyteller veto");
            SilentSwarm.Tick(World, due);
            Check(pending.Count == 0 && home.mapPawns.SpawnedShamblers.Count == before, "vetoed swarm fired or will retry");
            ruin.Tile = AtDistance(8);
            SilentSwarm.Schedule(ruin, "Ashford", false);
            Check(pending.Count == 1, "no plague swarm at eight tiles");
            difficulty.allowBigThreats = false;
            SilentSwarm.Tick(World, due + 8 * GenDate.TicksPerDay);
            SilentSwarm.Schedule(ruin, "Ashford", true);
            Check(pending.Count == 0 && home.mapPawns.SpawnedShamblers.Count == before, "swarm with major threats off");
            difficulty.allowBigThreats = true;
            SilentSwarm.Schedule(ruin, "Ashford", true);
            SeedMeals(town, 5);
            LivingWorldMod.Stored.anomalyTowns = false;
            TaintedFood.Reset();
            LivingWorldMod.Stored.anomalyTowns = true;
            Check(pending.Count == 0 && town.grey == 0, "switch left a swarm or carriers");
            Check(seen == WalkingDead.Discovered, "scheduling revealed the dead");
        }
        finally
        {
            LivingWorldMod.Stored.anomalyTowns = true;
            difficulty.allowBigThreats = true;
            Find.GameEnder.newWanderersCreatedTick = respite;
            TaintedFood.Clear(town);
        }
        var nearby = new List<PlanetTile>();
        Find.WorldGrid.GetTileNeighbors(town.Settlement.Tile, nearby);
        var snapshot = World.chronicle.Snapshot();
        var fall = World.chronicle.Record(LWChronicleDefOf.LW_TownSilent, "Ashford", tile: nearby[0], silent: true);
        try
        {
            fall.ticksAbs -= 30 * GenDate.TicksPerDay - 1;
            Check(World.chronicle.RecentSilent(SimClock.TicksAbs) && VisitorStories.StoryOf(World, town.Settlement) == HomeStory.SilentNeighbour, "neighbour forgot too soon");
            fall.ticksAbs--;
            Check(!World.chronicle.RecentSilent(SimClock.TicksAbs) && VisitorStories.StoryOf(World, town.Settlement) != HomeStory.SilentNeighbour, "neighbour still tells after thirty days");
        }
        finally { World.chronicle.Restore(snapshot); }
    }

    private static void SaveDead()
    {
        var site = (DestroyedSettlement)LivingWorldComponent.WorldObjectById(savedRuin);
        bool seen = WalkingDead.Discovered;
        var difficulty = Find.Storyteller.difficulty;
        foreach (int size in new[] { 2, 4, 8 })
        {
            var caravan = RuinChecks.MakeCaravan(site, size);
            List<PawnKindDef> Draw(int age)
            {
                Rand.PushState(7017);
                try { return SilentDead.Draw(caravan, age); }
                finally { Rand.PopState(); }
            }
            try
            {
                float points;
                Rand.PushState(7017);
                try { points = StorytellerUtility.DefaultThreatPointsNow(caravan); }
                finally { Rand.PopState(); }
                var full = Draw(0);
                int half = (full.Count + 1) / 2;
                float spent = full.Sum(k => k.combatPower);
                Check(full.Count is >= 3 and <= 30 && spent <= System.Math.Max(120f, points * 0.6f) + 0.01f
                    && (full.Count == 30 || spent + 40f > points * 0.6f), $"walkers for {size}, {spent} of {points} points");
                Check(Draw(1).Count == half && Draw(4).Count == half && Draw(5).Count == 0, $"age steps for {size}");
                Log.Message($"[LivingWorld:test] silent-ano {size} colonists, {points:F0} points, {full.Count} walkers, {half} after one year");
                difficulty.allowBigThreats = false;
                Check(Draw(0).Count == 0, "walkers with major threats off");
                difficulty.allowBigThreats = true;
                LivingWorldMod.Stored.anomalyTowns = false;
                Check(Draw(0).Count == 0, "walkers with Anomaly in towns off");
            }
            finally
            {
                LivingWorldMod.Stored.anomalyTowns = true;
                difficulty.allowBigThreats = true;
                RuinChecks.CleanupCaravan(caravan);
            }
        }
        Check(seen == WalkingDead.Discovered, "the threat draw revealed the dead");
        RuinPeople.TestOutlaws = true;
        try { RuinExpeditions.Enter(RuinChecks.MakeCaravan(site, 4), site); }
        finally { RuinPeople.TestOutlaws = null; }
        var map = site.Map;
        var dead = map.mapPawns.SpawnedShamblers;
        var expedition = site.GetComponent<RuinExpeditionComp>();
        if (!seen)
        {
            Check(!WalkingDead.Discovered && dead.Count == 0 && expedition.hidden?.Count >= 3, "arrival revealed unseen walkers");
            SilentDead.Reveal(map, expedition);
            Check(dead.All(p => !p.Position.Fogged(map)) && (dead.Count > 0 || !WalkingDead.Discovered),
                "a fogged room revealed a walker");
            foreach (var hidden in expedition.hidden ?? new()) map.fogGrid.Unfog(hidden.cell);
            SilentDead.Reveal(map, expedition);
            Check(WalkingDead.Discovered && expedition.hidden == null, "revealed houses did not yield walkers");
        }
        walkers = dead.Count;
        Check(walkers is >= 3 and <= 30 && dead.All(p => p.GetLord() == null && RuinMapGeneration.HouseCells.Contains(p.Position)
            && p.Position.DistanceToEdge(map) >= 30 && Lasts(p)), "walkers outside houses, hunting or expiring");
        Check(!map.mapPawns.AllPawnsSpawned.Any(p => p.RaceProps.Humanlike && p.Faction != Faction.OfPlayer && !p.IsShambler),
            "outlaws in a silent town");
        Check(map.exitMapGrid.MapUsesExitGrid || site.GetComponent<FormCaravanComp>()?.CanFormOrReformCaravanNow == true,
            "the caravan cannot leave");
        var visitor = map.mapPawns.FreeColonistsSpawned.First();
        var walker = dead.OrderByDescending(p => p.Position.DistanceToSquared(visitor.Position)).First();
        walker.mindState.enemyTarget = visitor;
        posts = dead.ToDictionary(p => p.thingIDNumber, p => p.Position);
        LivingWorldMod.Stored.anomalyTowns = false;
        try { expedition.CompTickInterval(30); }
        finally { LivingWorldMod.Stored.anomalyTowns = true; }
        Check(walker.mindState.enemyTarget == null, "walker kept chasing a colonist at the exit");
        walker.Position = GenRadial.RadialCellsAround(walker.Position, 10f, false)
            .First(c => c.Standable(map) && c.GetFirstPawn(map) == null);
        walker.Notify_Teleported();
        var record = RuinExpeditions.FindRecord(World, site.ID);
        string text = RuinExpeditions.EntryText(World, site, record, Faction.OfEntities);
        Check(text.Contains("LW_Ruin_Walkers".Translate().Resolve()) && !text.ToLowerInvariant().Contains("shambler"), "ruin entry");
        var near = (DestroyedSettlement)WorldObjectMaker.MakeWorldObject(WorldObjectDefOf.DestroyedSettlement);
        near.Tile = AtDistance(8);
        swarmRuin = near.ID;
        SilentSwarm.Schedule(near, "Ashford", false);
        swarmDue = World.silentSwarms.Single(s => s.ruinId == swarmRuin).due;
    }

    private static bool Lasts(Pawn pawn) => pawn.health.hediffSet.GetFirstHediffOfDef(HediffDefOf.Shambler)
        ?.TryGetComp<HediffComp_DisappearsAndKills>()?.disabled == true;

    private static void ReloadDead()
    {
        var ruin = (DestroyedSettlement)LivingWorldComponent.WorldObjectById(savedRuin);
        var dead = ruin.Map.mapPawns.SpawnedShamblers;
        Check(dead.Count == walkers && dead.All(Lasts), "walkers lost on reload");
        var saved = ruin.GetComponent<RuinExpeditionComp>().houses;
        Check(saved != null && posts.All(pair => saved.TryGetValue(pair.Key, out var cell) && cell == pair.Value),
            "walker posts shifted on reload");
        var swarm = World.silentSwarms.Single(s => s.ruinId == swarmRuin);
        Check(swarm.due == swarmDue && swarm.mapId == Neighbourhood.Home.uniqueID && swarm.town == "Ashford",
            "swarm changed on reload");
    }

    // Last, so the real incident cannot reach the unattended colony during the plan.
    private static void FireSwarm()
    {
        var home = Neighbourhood.Home;
        var pending = World.silentSwarms;
        pending.RemoveAll(s => s.ruinId != swarmRuin); // The meal fixture may also have been nearby.
        int respite = Find.GameEnder.newWanderersCreatedTick;
        var difficulty = Find.Storyteller.difficulty;
        float scale = difficulty.threatScale;
        var letters = Find.LetterStack.LettersListForReading.ToList();
        bool seen = WalkingDead.Discovered;
        try
        {
            Find.GameEnder.newWanderersCreatedTick = SimClock.Now - 6 * GenDate.TicksPerDay;
            // The game sends no swarm to a colony worth less than its smallest group: far above that here.
            difficulty.threatScale = 10f;
            IncidentDef def = IncidentDefOf.ShamblerSwarm;
            IncidentParms parms = StorytellerUtility.DefaultParmsNow(def.category, home);
            string asked = $" (points {parms.points:F0}, needed {Faction.OfEntities.def.MinPointsToGeneratePawnGroup(PawnGroupKindDefOf.Shamblers):F0}, "
                + $"allowed {def.Worker.CanFireNow(parms)}, game ending {Find.GameEnder.gameEnding}, big threats {difficulty.allowBigThreats})";
            Log.Message("[LivingWorld:test] silent-ano swarm" + asked);
            int before = home.mapPawns.SpawnedShamblers.Count;
            int threats = Find.StoryWatcher.statsRecord.numThreatBigs;
            SilentSwarm.Tick(World, swarmDue);
            int after = home.mapPawns.SpawnedShamblers.Count;
            SilentSwarm.Tick(World, swarmDue + 1);
            Check(home.StoryState.LastThreatBigTick == Find.TickManager.TicksGame && Find.StoryWatcher.statsRecord.numThreatBigs == threats + 1,
                "storyteller did not record exactly one major threat" + asked);
            Check(after > before && home.mapPawns.SpawnedShamblers.Count == after && pending.All(s => s.ruinId != swarmRuin),
                "swarm did not come exactly once" + asked);
            var added = Find.LetterStack.LettersListForReading.Except(letters).OfType<ChoiceLetter>().ToList();
            Check(added.Count > 0 && added.Any(l => l.Text.Resolve().Contains("Ashford")) == seen,
                "missing swarm letter or early town clue");
        }
        finally
        {
            difficulty.threatScale = scale;
            Find.GameEnder.newWanderersCreatedTick = respite;
        }
        pending.Add(new SilentSwarm { due = SimClock.Now + GenDate.TicksPerDay, ruinId = swarmRuin, mapId = home.uniqueID, town = "Ashford" });
    }
}
