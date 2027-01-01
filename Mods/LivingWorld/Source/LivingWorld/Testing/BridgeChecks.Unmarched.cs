using System;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using RimWorld.Planet;
using Verse;
using Verse.AI.Group;

namespace LivingWorld.Testing
{
    /// <summary>Raids that do not march (plan bridge): each says why in the log, and in its letter when a people comes on foot.</summary>
    public static partial class BridgeChecks
    {
        /// <summary>A raid incident of another mod: its own worker, which our worker never sees.</summary>
        internal sealed class OtherModsRaid : IncidentWorker_RaidEnemy { }

        /// <summary>Runs the raid through <c>TryExecute</c>, as the storyteller does, and takes its people off the map again. The letter's text, or null.</summary>
        internal static string FireAtOnce(Map map, IncidentWorker worker, IncidentParms parms, out bool ran)
        {
            UnmarchedRaids.LastLine = null;
            var lords = new HashSet<Lord>(map.lordManager.lords);
            var pawns = new HashSet<Pawn>(map.mapPawns.AllPawnsSpawned);
            var letters = new HashSet<Letter>(Find.LetterStack.LettersListForReading);
            try
            {
                ran = worker.TryExecute(parms);
                return Find.LetterStack.LettersListForReading.OfType<ChoiceLetter>().Where(l => !letters.Contains(l) && l.def == LetterDefOf.ThreatBig)
                    .Select(l => l.Text.Resolve()).FirstOrDefault();
            }
            finally
            {
                foreach (WorldParty band in WorldParty.All.Where(p => p.deferredParms == parms).ToList()) RetireBand(map, band);
                foreach (Lord lord in map.lordManager.lords.Where(l => !lords.Contains(l)).ToList())
                {
                    foreach (Pawn pawn in lord.ownedPawns.ToList()) pawn.Destroy();
                    if (map.lordManager.lords.Contains(lord)) map.lordManager.RemoveLord(lord);
                }
                foreach (Pawn pawn in map.mapPawns.AllPawnsSpawned.Where(p => !pawns.Contains(p) && p.Faction == parms.faction).ToList()) pawn.Destroy();
            }
        }

        internal static IncidentParms RaidOf(Map map, Faction faction, PawnsArrivalModeDef arrival)
        {
            IncidentParms parms = StorytellerUtility.DefaultParmsNow(IncidentCategoryDefOf.ThreatBig, map);
            parms.faction = faction;
            parms.points = 300f;
            parms.raidStrategy = RaidStrategyDefOf.ImmediateAttack;
            parms.raidArrivalMode = arrival;
            return parms;
        }

        private static void UnmarchedLetters(Map map, Faction enemy)
        {
            if (enemy == null)
            {
                RetryResult("unmarched letters", "SKIP: no war band could set out");
                return;
            }
            var problems = new List<string>();
            string noTown = "LW_RaidUnseenNoTown".Translate(enemy.NameColored.Named("FACTION")).Resolve();
            string noRoom = "LW_RaidUnseenNoRoom".Translate().Resolve(), other = "LW_RaidUnseen".Translate().Resolve();
            string[] all = { noTown, noRoom, other };
            IncidentWorker ours = IncidentDefOf.RaidEnemy.Worker;

            void Expect(string what, IncidentWorker worker, IncidentParms parms, string reason, string sentence)
            {
                string text = FireAtOnce(map, worker, parms, out bool ran);
                string line = UnmarchedRaids.LastLine;
                Log.Message($"[LivingWorld:test] unmarched, {what}: '{line ?? "no line"}', letter '{text?.Replace("\n", " / ") ?? "none"}'");
                if (!ran || text == null) problems.Add($"{what}: the raid did not come (ran {ran}, letter {text != null})");
                else if (sentence != null ? !text.EndsWith(sentence, StringComparison.Ordinal) : all.Any(text.Contains))
                    problems.Add($"{what}: the letter {(sentence != null ? $"does not end with '{sentence}'" : "speaks of nobody seeing them")}");
                if (line == null || !line.Contains(reason) || !line.Contains(parms.faction.Name)) problems.Add($"{what}: the log says '{line}', not '{reason}'");
            }

            int max = LivingWorldMod.Settings.maxParties;
            try
            {
                LivingWorldMod.Settings.maxParties = 0;
                Expect("full map", ours, RaidOf(map, enemy, PawnsArrivalModeDefOf.EdgeWalkIn), "no room for another party", noRoom);
            }
            finally { LivingWorldMod.Settings.maxParties = max; }

            List<CompSettlementLife> towns = LivingWorldComponent.Instance.StateFor(enemy).settlements.Where(s => s.initialized).ToList();
            try
            {
                foreach (CompSettlementLife s in towns) s.initialized = false;
                Expect("no town", ours, RaidOf(map, enemy, PawnsArrivalModeDefOf.EdgeWalkIn), "no town can send it: 0 towns", noTown);
            }
            finally
            {
                foreach (CompSettlementLife s in towns) s.initialized = true;
            }

            IncidentParms forced = RaidOf(map, enemy, PawnsArrivalModeDefOf.EdgeWalkIn);
            forced.forced = true;
            Expect("forced", ours, forced, "it was forced", other);
            IncidentParms quest = RaidOf(map, enemy, PawnsArrivalModeDefOf.EdgeWalkIn);
            quest.questTag = "LW_TestQuest";
            Expect("quest", ours, quest, "it belongs to a quest", null);
            Expect("drop pods", ours, RaidOf(map, enemy, PawnsArrivalModeDefOf.EdgeDrop), "it does not arrive on foot", null);
            if (Faction.OfMechanoids != null)
                Expect("mechanoids", ours, RaidOf(map, Faction.OfMechanoids, PawnsArrivalModeDefOf.EdgeWalkIn), "its faction has no simulated towns", null);
            var foreign = new OtherModsRaid { def = IncidentDefOf.RaidEnemy };
            Expect("another mod's raid", foreign, RaidOf(map, enemy, PawnsArrivalModeDefOf.EdgeWalkIn), "another incident's own raid", null);

            // One that marches: no line when it sets out, and its letter on arrival says nothing of the kind.
            UnmarchedRaids.LastLine = null;
            var before = new HashSet<Letter>(Find.LetterStack.LettersListForReading);
            WorldParty band = DispatchBand(map, enemy, 300f, PawnsArrivalModeDefOf.EdgeWalkIn, null);
            if (band == null) problems.Add("marched: no war band set out");
            else
            {
                bool arrived = band.kind.Worker.ArrivedAtDestination(band);
                string text = string.Join("\n", Find.LetterStack.LettersListForReading.OfType<ChoiceLetter>().Where(l => !before.Contains(l)).Select(l => l.Text.Resolve()));
                if (!arrived) problems.Add("marched: the band did not attack");
                if (all.Any(text.Contains)) problems.Add("marched: its letter speaks of nobody seeing them");
                if (UnmarchedRaids.LastLine != null) problems.Add($"marched: the log says '{UnmarchedRaids.LastLine}'");
            }
            RetryResult("unmarched letters", problems.Count == 0 ? "ok" : "FAILED, " + string.Join("; ", problems));
        }
    }
}
