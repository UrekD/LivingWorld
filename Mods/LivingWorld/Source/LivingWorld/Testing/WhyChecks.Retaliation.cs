using System.Collections.Generic;
using System.IO;
using System.Linq;
using RimWorld;
using RimWorld.Planet;
using Verse;
using Verse.AI.Group;

namespace LivingWorld.Testing
{
    /// <summary>Plan "why", the raid a side called for when no band carries it: the colony takes a side, the enemy's raid is pending over a save, and the game
    /// runs it with war bands off. Its letter answers with the choice, as a band's does, and still does after another load; a storyteller's raid of the same people does not.</summary>
    internal static partial class WhyChecks
    {
        private const string Slot = "LW-why-retaliation";
        private static int raidWar = -1, raidEnemy = -1, raidCause = -1, raidLetter = -1;
        private static string raidAnswer;

        private static void StageRetaliation()
        {
            var comp = LivingWorldComponent.Instance;
            WorldDanger danger = LivingWorldMod.Settings.worldDanger;
            try
            {
                War w = comp.wars.Find(x => x.chronicleId == warEntryId);
                Faction side = comp.FactionById(w?.factionA ?? -1), enemy = comp.FactionById(w?.factionB ?? -1);
                if (!Precondition(w is { Active: true } && side != null && enemy != null, "retaliation: the declared war")) return;
                Sides.TestRange = float.PositiveInfinity;
                LivingWorldMod.Settings.worldDanger = WorldDanger.Standard;
                comp.revenge.Clear();
                SidesChecks.ExactGoodwill(side, 10);
                SidesChecks.ExactGoodwill(enemy, 10); // first out of any hostility, then near its edge
                SidesChecks.ExactGoodwill(enemy, -60);
                if (!Precondition(Sides.Take(comp, w, side) && enemy.HostileTo(Faction.OfPlayer), $"retaliation: a side that turns the enemy hostile ({enemy.PlayerGoodwill})")) return;
                PendingRevenge sent = comp.revenge.Find(r => r.factionId == enemy.loadID);
                if (!Precondition(sent is { causeId: >= 0 }, "retaliation: the choice called for a raid")) return;
                sent.queued = true; // handed to the storyteller
                (raidWar, raidEnemy, raidCause) = (w.id, enemy.loadID, sent.causeId);
                SaveLimits(comp);
                if (!Precondition(AutoTest.SecondLoadName == null && File.Exists(GenFilePaths.FilePathForSavedGame(Slot)), "retaliation: a second slot")) return;
                AutoTest.SecondLoadName = Slot;
                AutoTest.AfterSecondLoad.Add(() => File.Delete(GenFilePaths.FilePathForSavedGame(Slot)));
            }
            catch (System.Exception e) { problems.Add("why: retaliation, staged, threw " + e); }
            finally
            {
                Sides.TestRange = null;
                LivingWorldMod.Settings.worldDanger = danger;
            }
        }

        private static void Retaliation()
        {
            if (raidCause < 0) return; // told as skipped when it was staged
            var comp = LivingWorldComponent.Instance;
            Map map = Neighbourhood.Home;
            Faction enemy = comp.FactionById(raidEnemy);
            StorytellerComp source = Find.Storyteller.storytellerComps.FirstOrDefault();
            PendingRevenge pending = comp.revenge.Find(r => r.factionId == raidEnemy && r.queued);
            ChronicleEntry took = comp.chronicle.Get(raidCause);
            bool bands = LivingWorldMod.Settings.raidsAsWarBands;
            int respite = Find.GameEnder.newWanderersCreatedTick;
            var pawns = new HashSet<Pawn>(map.mapPawns.AllPawnsSpawned);
            var lords = new HashSet<Lord>(map.lordManager.lords);
            try
            {
                if (!Precondition(enemy != null && source != null && pending?.causeId == raidCause && took?.def == LWChronicleDefOf.LW_PlayerTookSide, "retaliation: the pending raid and its cause after the reload")) return;
                WhyDraft marched = Why.Begin();
                Revenge.Explain(marched, pending, led: false);
                string cause = Why.Text(comp, new WhyRecord { facts = { marched.Facts[0] } }, null);
                Expect(marched.Facts[0].kind == WhyKind.Cause && cause.Contains(took.text.StripTags()), "a band's Why? does not begin with the side the colony took: " + cause);

                LivingWorldMod.Settings.raidsAsWarBands = false;
                Find.GameEnder.newWanderersCreatedTick = Find.TickManager.TicksGame - 6 * GenDate.TicksPerDay; // as in Callers
                IncidentParms Raid()
                {
                    IncidentParms parms = StorytellerUtility.DefaultParmsNow(IncidentCategoryDefOf.ThreatBig, map);
                    parms.faction = enemy;
                    parms.points = 500f;
                    parms.raidStrategy = RaidStrategyDefOf.ImmediateAttack;
                    parms.raidArrivalMode = PawnsArrivalModeDefOf.EdgeWalkIn;
                    parms.bypassStorytellerSettings = true;
                    return parms;
                }
                Letter Fired(string what, System.Func<bool> fire)
                {
                    var before = new HashSet<Letter>(Find.LetterStack.LettersListForReading);
                    bool ran = fire();
                    Letter letter = Find.LetterStack.LettersListForReading.FirstOrDefault(l => !before.Contains(l) && l.def == LetterDefOf.ThreatBig && l.relatedFaction == enemy);
                    return Precondition(ran && letter != null, $"retaliation: {what} came with its letter (ran {ran})") ? letter : null;
                }
                IncidentParms own = Raid(), avenging = Raid();
                avenging.questTag = Revenge.QuestTag;
                if (Fired("the enemy's raid", () => IncidentDefOf.RaidEnemy.Worker.TryExecute(avenging)) is Letter raid)
                {
                    raidLetter = raid.ID;
                    raidAnswer = Why.Answer(raid);
                    Expect(raidAnswer == cause, $"the raid no band carried does not answer with the side the colony took: '{raidAnswer}', a band says '{cause}'");
                    Expect(!comp.revenge.Contains(pending), "the raid ran and is still pending");
                    Log.Message("[LivingWorld:test] why: retaliation letter answer:\n" + raidAnswer);
                }
                if (Fired("a storyteller's raid", () => Find.Storyteller.TryFire(new FiringIncident(IncidentDefOf.RaidEnemy, source, own))) is Letter plain)
                    Expect(Why.Answer(plain) == "LW_Why_Storyteller".Translate().Resolve(), "a storyteller's raid of the same people is told by: " + Why.Answer(plain));
            }
            catch (System.Exception e) { problems.Add("why: retaliation threw " + e); }
            finally
            {
                LivingWorldMod.Settings.raidsAsWarBands = bands;
                Find.GameEnder.newWanderersCreatedTick = respite;
                foreach (Pawn p in map.mapPawns.AllPawnsSpawned.Where(p => !pawns.Contains(p) && p.Faction == enemy).ToList())
                {
                    p.DeSpawn();
                    Find.WorldPawns.PassToWorld(p);
                }
                foreach (Lord lord in map.lordManager.lords.Where(l => !lords.Contains(l)).ToList())
                {
                    comp.contexts.RemoveAll(c => c.lordId == lord.loadID);
                    map.lordManager.RemoveLord(lord);
                }
                if (comp.wars.Find(x => x.id == raidWar) is { Active: true } w) Diplomacy.EndWar(w, "Why fixture end");
            }
        }

        /// <summary>The same letter, read after another load.</summary>
        private static void RetaliationRead()
        {
            if (raidLetter < 0) return;
            Letter raid = Find.LetterStack.LettersListForReading.Find(l => l.ID == raidLetter);
            if (Precondition(raid != null, "retaliation: the raid's letter after another load")) Expect(Why.Answer(raid) == raidAnswer, $"after another load the raid's letter answers '{Why.Answer(raid)}', before '{raidAnswer}'");
        }
    }
}
