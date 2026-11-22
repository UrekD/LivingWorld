using System.Collections.Generic;
using System.Linq;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace LivingWorld.Testing
{
    /// <summary>
    /// Before the halfway save: which pawn relations point at a pawn that will not be saved. Vanilla's save check warns "referenced but not deep-saved" and the load logs a lost
    /// reference; heavy mod sets show a few of them. This names where each one comes from (the owner, the dangling pawn and who still holds it) so a fault of ours can be told from
    /// another mod's. It never fails a run.
    /// </summary>
    internal static class RelationAudit
    {
        private const int MaxLines = 10;

        internal static void BeforeSave()
        {
            try
            {
                Audit();
            }
            catch (System.Exception e)
            {
                Log.Message($"[LivingWorld:test] relation audit: failed ({e.GetType().Name}: {e.Message})");
            }
        }

        private static void Audit()
        {
            var owners = new List<(Pawn pawn, string situation)>();
            var seen = new HashSet<Pawn>();
            void Add(Pawn p, string situation)
            {
                if (p != null && seen.Add(p)) owners.Add((p, situation));
            }
            foreach (Pawn p in Find.WorldPawns.AllPawnsAliveOrDead) Add(p, "world");
            foreach (Map map in Find.Maps)
                foreach (Pawn p in map.mapPawns.AllPawns) Add(p, $"map {map.uniqueID}{(map.IsPlayerHome ? " (home)" : "")}");
            foreach (Caravan caravan in Find.WorldObjects.Caravans)
                foreach (Pawn p in caravan.PawnsListForReading) Add(p, "caravan");
            int dangling = 0;
            var lines = new List<string>();
            foreach ((Pawn owner, string situation) in owners)
            {
                List<DirectPawnRelation> relations = owner.relations?.DirectRelations;
                if (relations == null) continue;
                foreach (DirectPawnRelation r in relations)
                {
                    Pawn other = r.otherPawn;
                    if (other == null || !Dangling(other)) continue;
                    dangling++;
                    if (lines.Count >= MaxLines) continue;
                    Figure figure = Figures.Of(other);
                    lines.Add($"{Describe(owner)} ({situation}) -> {r.def?.defName} -> {Describe(other)} discarded={other.Discarded} destroyed={other.Destroyed} dead={other.Dead} " +
                              $"holder={other.ParentHolder?.ToString() ?? "-"} figure={figure?.id ?? -1}");
                }
            }
            Log.Message($"[LivingWorld:test] relation audit: {dangling} dangling");
            foreach (string line in lines) Log.Message($"[LivingWorld:test] relation audit:   {line}");
        }

        /// <summary>The pawn is discarded, destroyed without dying, or in no world list, on no map and in no holder: it will not be saved.</summary>
        private static bool Dangling(Pawn other) =>
            other.Discarded || (other.Destroyed && !other.Dead) || !(Find.WorldPawns.Contains(other) || other.Spawned || other.ParentHolder != null);

        private static string Describe(Pawn p) => $"{p.LabelShort} ({p.kindDef?.defName}, {p.Faction?.Name ?? "no faction"})";
    }
}
