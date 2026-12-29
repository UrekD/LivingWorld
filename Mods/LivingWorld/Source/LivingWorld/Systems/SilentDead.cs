using System.Collections.Generic;
using System.Linq;
using RimWorld;
using RimWorld.Planet;
using Verse;
using Verse.AI;
using Verse.AI.Group;

namespace LivingWorld;

internal sealed class HiddenWalker : IExposable
{
    internal string kind;
    internal IntVec3 cell;

    public void ExposeData()
    {
        Scribe_Values.Look(ref kind, "kind");
        Scribe_Values.Look(ref cell, "cell");
    }
}

internal static class SilentDead
{
    internal const int MaxAge = 5;
    internal static bool Allowed => TaintedFood.On && Find.Storyteller.difficulty.allowBigThreats;

    // Draw from the game's group before making any pawns. Reserve enough for three,
    // then halve the head count after the first year, rounding up.
    internal static List<PawnKindDef> Draw(Caravan caravan, int years)
    {
        var drawn = new List<PawnKindDef>();
        if (years >= MaxAge || !Allowed) return drawn;
        var options = Faction.OfEntities.def.pawnGroupMakers.Where(g => g.kindDef == PawnGroupKindDefOf.Shamblers)
            .SelectMany(g => g.options).Where(o => o.Cost > 0f).ToList();
        if (options.Count == 0) return drawn;
        float least = options.Min(o => o.Cost);
        float left = System.Math.Max(least * 3, 0.6f * StorytellerUtility.DefaultThreatPointsNow(caravan));
        while (drawn.Count < 30)
        {
            float budget = left - least * System.Math.Max(0, 2 - drawn.Count);
            if (!options.Where(o => o.Cost <= budget).TryRandomElementByWeight(o => o.selectionWeight, out var pick)) break;
            drawn.Add(pick.kind);
            left -= pick.Cost;
        }
        if (years > 0) drawn.RemoveRange((drawn.Count + 1) / 2, drawn.Count / 2);
        return drawn;
    }

    // A vanilla shambler keeps chasing a reachable enemy even after losing sight.
    // Drop distant targets and leave a path out. Only older saves lack spawn posts.
    internal static void StopPursuit(Map map, Dictionary<int, IntVec3> houses)
    {
        var walkers = map.mapPawns.SpawnedShamblers;
        for (int i = walkers.Count - 1; i >= 0; i--)
        {
            Pawn pawn = walkers[i];
            if (pawn.Faction != Faction.OfEntities || pawn.GetLord() != null
                || pawn.health.hediffSet.GetFirstHediffOfDef(HediffDefOf.Shambler)?.TryGetComp<HediffComp_DisappearsAndKills>()?.disabled != true) continue;
            if (!houses.TryGetValue(pawn.thingIDNumber, out var post)) continue;
            var target = pawn.mindState.enemyTarget;
            if (target == null || !target.Spawned || target.Map != map || pawn.Position.InHorDistOf(target.Position, 2f)) continue;
            if (target.Position.DistanceToEdge(map) >= 16 && post.InHorDistOf(target.Position, 20f)) continue;
            pawn.mindState.enemyTarget = null;
            if (pawn.CurJobDef == JobDefOf.AttackMelee) pawn.jobs.EndCurrentJob(JobCondition.InterruptForced);
        }
    }

    // No assault or travelling lord. A shambler on its own notices nearby targets
    // within sight. Keep the entry strip clear so a caravan can walk straight out.
    internal static Faction InHouses(Map map, Caravan caravan, int years, List<Pawn> made)
    {
        var kinds = Draw(caravan, years);
        if (kinds.Count == 0 || RuinMapGeneration.HouseCells.NullOrEmpty()) return null;
        var cells = RuinMapGeneration.HouseCells.Where(c => c.Standable(map) && c.GetFirstPawn(map) == null
            && c.DistanceToEdge(map) >= 30).ToList();
        if (cells.Count == 0) return null;
        cells.Shuffle();
        var homes = cells.OrderByDescending(c => c.Roofed(map)).ToList();
        // Turning a pawn unlocks its codex entry even before it spawns. Wait for
        // the caravan to enter and the room to open before generating an unknown kind.
        var ruin = map.Parent.GetComponent<RuinExpeditionComp>();
        bool seen = DefDatabase<EntityCodexEntryDef>.GetNamedSilentFail("Shambler")?.Discovered == true;
        for (int i = 0; i < kinds.Count; i++)
        {
            IntVec3 cell = homes[i % homes.Count];
            if (seen) Spawn(map, kinds[i], cell, made);
            else (ruin.hidden ??= new()).Add(new HiddenWalker { kind = kinds[i].defName, cell = cell });
        }
        return Faction.OfEntities;
    }

    private static void Spawn(Map map, PawnKindDef kind, IntVec3 cell, List<Pawn> made = null)
    {
        Pawn pawn = PawnGenerator.GeneratePawn(new PawnGenerationRequest(kind, Faction.OfEntities,
            PawnGenerationContext.NonPlayer, map.Tile, forceGenerateNewPawn: true, canGeneratePawnRelations: false,
            allowPregnant: false));
        made?.Add(pawn);
        GenSpawn.Spawn(pawn, cell, map);
        var ruin = map.Parent.GetComponent<RuinExpeditionComp>();
        (ruin.houses ??= new())[pawn.thingIDNumber] = pawn.Position;
        var timer = pawn.health.hediffSet.GetFirstHediffOfDef(HediffDefOf.Shambler)?.TryGetComp<HediffComp_DisappearsAndKills>();
        if (timer != null) timer.disabled = true;
    }

    internal static void Reveal(Map map, RuinExpeditionComp ruin)
    {
        var pending = ruin.hidden;
        if (pending == null) return;
        if (!Allowed) { ruin.hidden = null; return; }
        for (int i = pending.Count - 1; i >= 0; i--)
        {
            var walker = pending[i];
            if (walker.cell.Fogged(map)) continue;
            pending.RemoveAt(i);
            if (!walker.cell.Standable(map) || walker.cell.GetFirstPawn(map) != null
                || DefDatabase<PawnKindDef>.GetNamedSilentFail(walker.kind) is not { } kind) continue;
            try { Spawn(map, kind, walker.cell); }
            catch (System.Exception e) { LWLog.Error("ruin walker: " + e.GetBaseException().Message); }
        }
        if (pending.Count == 0) ruin.hidden = null;
    }
}
