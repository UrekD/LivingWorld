using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace LivingWorld.Testing
{
    /// <summary>
    /// Choose a side, slice C1 (specs/v22.md). Plan "side": a declaration between two peoples at peace with the colony gets a letter of its
    /// own, even under the digest policy, with the two sides first among its choices; offering and reading the choice draws nothing from Rand;
    /// taking a side moves goodwill by the tuned numbers, writes the enemy's grudge with its reason, the chronicle entry with the declaration as
    /// cause, shuts the enemy's towns and keeps its merchants away; a second war offers no choice while the colony stands; stepping back costs
    /// what the dialog says and opens the towns; the side ends with the war and the grudge stays to decay; a rematch takes the other side without
    /// a leftover; the fields survive the save and reload. A fixture that cannot be met is a loud SKIP.
    /// </summary>
    internal static partial class SidesChecks
    {
        private static readonly List<string> problems = new();
        private static int cases, skipped;
        private static string beforeSave;
        private static readonly FieldInfo RandIterations = typeof(Rand).GetField("iterations", BindingFlags.NonPublic | BindingFlags.Static);

        internal static void Register()
        {
            if (AutoTest.Plan != "side") return;
            AutoTest.OnBegin.Add(Run);
            AutoTest.BeforeSave.Add(StageRow);
            AutoTest.BeforeSave.Add(() => beforeSave = Snapshot(LivingWorldComponent.Instance));
            AutoTest.AfterReload.Add(AfterReload);
            AutoTest.AfterReload.Add(ReloadedRow);
            AutoTest.Checks.Add(Finish);
        }

        private static void Expect(bool ok, string message)
        {
            cases++;
            if (!ok) problems.Add("side: " + message);
        }

        private static bool Precondition(bool ok, string what)
        {
            if (ok) return true;
            skipped++;
            Log.Message("[LivingWorld:test] side: SKIPPED " + what);
            problems.Add("side: SKIPPED (required): " + what);
            return false;
        }

        private static IEnumerable<string> Finish()
        {
            Log.Message($"[LivingWorld:test] side: {cases} cases, {skipped} skipped, {problems.Count} problems");
            if (cases < 30) problems.Add($"side: only {cases} cases ran");
            return problems;
        }

        private static object Draws() => RandIterations?.GetValue(null);

        private static readonly HarmonyLib.AccessTools.FieldRef<DiaOption, string> OptionText = HarmonyLib.AccessTools.FieldRefAccess<DiaOption, string>("text");
        private static string TextOf(DiaOption o) => OptionText(o);

        private static string Snapshot(LivingWorldComponent comp) =>
            string.Join(";", comp.wars.Where(w => w.playerSide >= 0 || w.sideLetterId >= 0).Select(w => $"{w.id}:{w.playerSide}:{w.playerSideSince}:{w.playerSideUntil}:{w.sideLetterId}"));

        private static void AfterReload()
        {
            var comp = LivingWorldComponent.Instance;
            Expect(beforeSave != null && Snapshot(comp) == beforeSave, $"the side fields after the reload: {Snapshot(comp)} vs {beforeSave}");
        }

        private static void Run()
        {
            var comp = LivingWorldComponent.Instance;
            LetterPolicy policy = LivingWorldMod.Settings.letterPolicy;
            try
            {
                Sides.TestRange = float.PositiveInfinity;
                LivingWorldMod.Settings.letterPolicy = LetterPolicy.Digest; // the digest would swallow the declaration: the choice must still get its letter
                All(comp);
            }
            catch (System.Exception e)
            {
                problems.Add("side: threw " + e);
            }
            finally
            {
                LivingWorldMod.Settings.letterPolicy = policy;
                Sides.TestRange = null;
            }
        }

        /// <summary>Two live diplomatic peoples at peace with each other and with the colony, neither a client, each with a reachable town.</summary>
        internal static (FactionState a, FactionState b) Pair(LivingWorldComponent comp, Map home, HashSet<int> used, bool evenHostile = false)
        {
            var live = comp.factionStates.Where(s => s.faction is { defeated: false } f && Diplomacy.Diplomatic(f) && (evenHostile || !f.HostileTo(Faction.OfPlayer))
                && !Tributaries.IsClient(f) && !used.Contains(s.factionId) && Locality.Nearest(s, home.Tile, float.PositiveInfinity, out _) != null).ToList();
            foreach (FactionState a in live)
                foreach (FactionState b in live)
                    if (a != b && !Diplomacy.BornEnemy(a.faction, b.faction) && (evenHostile || !a.faction.HostileTo(b.faction)) && comp.wars.All(w => !w.Active || !w.Between(a.factionId, b.factionId)))
                        return (a, b);
            return default;
        }

        private static StandardLetter LetterOf(War w) => Find.LetterStack.LettersListForReading.OfType<StandardLetter>().FirstOrDefault(l => l.ID == w.sideLetterId);

        private static List<DiaOption> StandOptions(StandardLetter letter, Faction a, Faction b)
        {
            string standA = "LW_Sides_Stand".Translate(a.Name), standB = "LW_Sides_Stand".Translate(b.Name);
            return letter == null ? new List<DiaOption>() : letter.Choices.Where(o => TextOf(o) == standA || TextOf(o) == standB).ToList();
        }

        /// <summary>The Why? of the entry is these deeds and nothing else.</summary>
        private static bool Causes(ChronicleEntry e, params ChronicleEntry[] deeds) =>
            e != null && deeds.All(d => d != null) && Why.ForEntry(e.id) is { } r && r.facts.All(f => f.kind == WhyKind.Cause) && r.facts.Select(f => f.a).SequenceEqual(deeds.Select(d => d.id))
            && deeds.All(d => Why.Answer(e).Contains(d.text.StripTags()));

        private static Grievance GrudgeOnColony(LivingWorldComponent comp, Faction holder) =>
            comp.ExistingStateFor(holder)?.grievances.Find(g => g.otherFactionId == Faction.OfPlayer.loadID);

        private static void SetGoodwill(Faction f, int goodwill) =>
            f.TryAffectGoodwillWith(Faction.OfPlayer, goodwill - f.PlayerGoodwill, canSendMessage: false, canSendHostilityLetter: false);

        private static void All(LivingWorldComponent comp)
        {
            Map home = Neighbourhood.Home;
            if (!Precondition(home != null, "a home map")) return;
            var used = new HashSet<int>();
            var (sa, sb) = Pair(comp, home, used);
            if (!Precondition(sa != null, "two live diplomatic peoples at peace with each other and the colony, each with a reachable town")) return;
            Faction a = sa.faction, b = sb.faction;
            used.Add(a.loadID);
            used.Add(b.loadID);
            LivingWorldTuningDef t = Tuning.T;
            // Goodwill in the middle, so the numbers are not clamped and the enemy's loss does not make it hostile.
            SetGoodwill(a, 10);
            SetGoodwill(b, 10);
            int lettersBefore = Find.LetterStack.LettersListForReading.Count;

            // 1. The declaration: a letter of its own under the digest policy, the two sides first among its choices, no draw.
            War w1 = Diplomacy.DeclareWar(comp, a, b, "Side fixture cause");
            if (!Precondition(w1 != null && w1.chronicleId >= 0, "the declaration went through")) return;
            Expect(Sides.Qualifies(comp, w1), "the fixture war does not qualify");
            Expect(w1.sideLetterId >= 0, "the declaration's letter was not linked to the war");
            StandardLetter letter = LetterOf(w1);
            Expect(letter != null, "the declaration has no letter of its own on the stack (digest policy)");
            Expect(Find.LetterStack.LettersListForReading.Count == lettersBefore + 1, $"letters sent by the declaration: {Find.LetterStack.LettersListForReading.Count - lettersBefore} (one expected)");
            object draws = Draws();
            bool qualifies = Sides.Qualifies(comp, w1);
            List<DiaOption> options = StandOptions(letter, a, b);
            Expect(Equals(draws, Draws()), "offering the choice drew from Rand");
            Expect(qualifies && options.Count == 2, $"stand options on the letter: {options.Count} (two expected)");
            if (letter != null)
            {
                var all = letter.Choices.ToList();
                Expect(all.Count >= 2 && TextOf(all[0]) == "LW_Sides_Stand".Translate(a.Name).Resolve() && TextOf(all[1]) == "LW_Sides_Stand".Translate(b.Name).Resolve(), "the two sides are not the first choices: " + string.Join(" | ", all.Select(TextOf)));
                Expect(options.All(o => o.link != null && o.link.options.Count == 2), "a stand option does not lead to the ask with its two answers");
                string ask = Sides.AskText(a, b);
                Expect(ask.Contains(a.Name) && ask.Contains(b.Name) && ask.Contains($"+{Sides.After(a, t.sideGoodwill) - a.PlayerGoodwill} with") && ask.Contains($"-{b.PlayerGoodwill - Sides.After(b, -t.sideEnemyGoodwill)} with") && ask.Contains($"{b.Name} holds {Why.GrudgeWord(t.sideGrudge)} against"), "the ask does not name both peoples, the two numbers and the grudge: " + ask);
                Expect(ask.Contains($"({Sides.After(a, t.sideGoodwill)} after)") && ask.Contains($"({Sides.After(b, -t.sideEnemyGoodwill)} after"), "the ask does not say the goodwill after the click: " + ask);
                Expect(!ask.Contains("hostile)") , "the ask says hostile at goodwill " + Sides.After(b, -t.sideEnemyGoodwill) + ": " + ask);
            }
            Expect(Sides.RowText(w1) == null, "a war without a side has a row line");

            // 2. A second declaration offers the choice too, until the colony stands somewhere.
            var (sc, sd) = Pair(comp, home, used);
            War w2 = null;
            if (sc != null)
            {
                used.Add(sc.factionId);
                used.Add(sd.factionId);
                SetGoodwill(sc.faction, 10);
                SetGoodwill(sd.faction, 10);
                w2 = Diplomacy.DeclareWar(comp, sc.faction, sd.faction, "Side fixture cause 2");
                if (w2 != null) Expect(StandOptions(LetterOf(w2), sc.faction, sd.faction).Count == 2, "the second declaration offers no choice while the colony stands nowhere");
            }
            else Log.Message("[LivingWorld:test] side: no second pair for the one-war case");

            // 3. The colony stands with A: the numbers, the grudge, the entry, the letter answered.
            Settlement townB = sb.settlements.Select(s => s.Settlement).FirstOrDefault(s => s != null && s.Faction == b && s.Spawned);
            bool tradeBefore = townB != null && townB.CanTradeNow;
            bool couldRaid = Revenge.CanSchedule(b);
            int entriesBefore = comp.chronicle.entries.Count;
            int aBefore = a.PlayerGoodwill, bBefore = b.PlayerGoodwill, aAfter = Sides.After(a, t.sideGoodwill), bAfter = Sides.After(b, -t.sideEnemyGoodwill);
            Expect(aAfter >= aBefore + t.sideGoodwill && bAfter <= bBefore - t.sideEnemyGoodwill, $"the game's adjustment goes the other way: {aBefore}->{aAfter}, {bBefore}->{bAfter}");
            DiaOption yes = options.Count > 0 ? options[0].link.options[0] : null;
            Expect(yes != null && TextOf(yes) == "LW_Sides_Stand".Translate(a.Name).Resolve(), "the ask's first answer is not the stand");
            if (yes != null) yes.action();
            else Sides.Take(comp, w1, a);
            Expect(w1.playerSide == a.loadID && w1.playerSideSince == SimClock.Now && w1.playerSideUntil < 0, $"the side after the click: {w1.playerSide}/{w1.playerSideSince}/{w1.playerSideUntil}");
            Expect(a.PlayerGoodwill == aAfter, $"goodwill with the side: {aBefore} -> {a.PlayerGoodwill}, the ask said {aAfter}");
            Expect(b.PlayerGoodwill == bAfter, $"goodwill with the enemy: {bBefore} -> {b.PlayerGoodwill}, the ask said {bAfter}");
            Grievance grudge = GrudgeOnColony(comp, b);
            Expect(grudge != null && Mathf.Abs(grudge.amount - t.sideGrudge) < 0.01f && grudge.reason == "LW_Grudge_TookSide".Translate(a.Name).Resolve() && grudge.sinceTicks == SimClock.Now,
                $"the enemy's grudge: {grudge?.amount} '{grudge?.reason}'");
            ChronicleEntry took = comp.chronicle.entries.Skip(entriesBefore).FirstOrDefault(e => e.def == LWChronicleDefOf.LW_PlayerTookSide);
            Expect(took != null && took.causeId == w1.chronicleId && took.involvesPlayer && took.factionA == a.loadID && took.factionB == b.loadID, "the chronicle entry of the choice, with the declaration as its cause");
            Expect(took != null && took.text.Contains(a.Name) && took.text.Contains(b.Name), "the entry names both peoples: " + took?.text);
            ChronicleEntry declared = comp.chronicle.Get(w1.chronicleId);
            Expect(Causes(took, declared), "the Why? of the choice is not the declaration: " + Why.Answer(took));
            Expect(letter == null || Why.Answer(letter) == Why.Answer(declared) && Why.Answer(declared) != null, "the declaration's letter lost its own Why?: " + Why.Answer(letter));
            Expect(w1.sideLetterId < 0 && (letter == null || letter.ArchivedOnly), "the answered letter still sits on the stack or on the war");
            Expect(letter == null || StandOptions(letter, a, b).Count == 0, "the answered letter still offers the sides");
            Expect(Sides.Current(comp) == w1 && Sides.Enemy(comp) == b && Sides.Standing(w1), "Current, Enemy and Standing after the choice");
            Expect(Sides.RowText(w1) == "LW_Sides_Row".Translate(a.Name).Resolve(), "the row line: " + Sides.RowText(w1));
            bool raid = comp.revenge.Any(r => r.factionId == b.loadID && r.causeId == (took?.id ?? -2));
            Expect(raid == (couldRaid && b.HostileTo(Faction.OfPlayer)), $"the enemy's war raid: scheduled={raid}, could={couldRaid}, hostile={b.HostileTo(Faction.OfPlayer)} (only a hostile enemy sends one)");

            // 4. The enemy's towns are shut and its merchants stay away; the side's are not.
            Expect(Sides.ShutTo(b) && !Sides.ShutTo(a) && !Sides.ShutTo(Faction.OfPlayer), "ShutTo: the enemy yes, the side and the colony no");
            float range = Neighbourhood.RadiusNoStore(home.Tile, Neighbours.Range);
            Expect(!Locality.Inspect(b, home.Tile, range, _ => false, includeDistant: true).Peaceful, "the enemy still counts as a peaceful sender of merchants");
            Locality.Sender sideSender = Locality.Inspect(a, home.Tile, range, _ => false, includeDistant: true);
            Expect(sideSender.Distance > range || sideSender.Peaceful == !a.HostileTo(Faction.OfPlayer), "the side's merchants are kept away");
            var worker = new IncidentWorker_TraderCaravanArrival_LW { def = IncidentDefOf.TraderCaravanArrival };
            var parms = new IncidentParms { target = home };
            Expect(!worker.FactionCanBeGroupSource(b, parms), "the storyteller may still pick the enemy's trader caravan");
            if (townB != null)
            {
                Expect(!townB.CanTradeNow, "the enemy's town still trades (CanTradeNow)");
                FloatMenuAcceptanceReport trade = CaravanArrivalAction_Trade.CanTradeWith(null, townB);
                Expect(!trade.Accepted && trade.FailReason == "LW_Sides_ShutReason".Translate(a.Name).Resolve(), $"the trade option's reason: '{trade.FailReason}'");
                FloatMenuAcceptanceReport visit = CaravanArrivalAction_VisitSettlement.CanVisit(null, townB);
                Expect(!visit.Accepted && visit.FailReason == "LW_Sides_ShutReason".Translate(a.Name).Resolve(), $"the visit option's reason: '{visit.FailReason}'");
                Expect(Sides.InspectLine(townB) == "LW_Sides_Inspect".Translate(a.Name).Resolve(), "the enemy town's inspect line");
                Expect(townB.GetComponent<CompSettlementLife>()?.CompInspectStringExtra()?.Contains(Sides.InspectLine(townB)) == true, "the inspect string lacks the line");
            }
            else Log.Message("[LivingWorld:test] side: the enemy has no spawned town for the gate cases");
            Settlement townA = sa.settlements.Select(s => s.Settlement).FirstOrDefault(s => s != null && s.Faction == a && s.Spawned);
            if (townA != null) Expect(Sides.InspectLine(townA) == null && Sides.ShutReason(townA) == null, "the side's town reads as shut");

            // 5. One war, one side: the other side is refused, the second war offers nothing now.
            int aNow = a.PlayerGoodwill, bNow = b.PlayerGoodwill;
            Expect(!Sides.Take(comp, w1, b) && w1.playerSide == a.loadID && a.PlayerGoodwill == aNow && b.PlayerGoodwill == bNow, "the other side of the same war was taken");
            Expect(!Sides.Take(comp, w1, a), "the same side was taken twice");
            if (w2 != null)
            {
                Expect(!Sides.Qualifies(comp, w2), "a second war qualifies while the colony stands in one");
                Expect(StandOptions(LetterOf(w2), sc.faction, sd.faction).Count == 0, "the second war's letter still offers the sides");
                Expect(!Sides.Take(comp, w2, sc.faction) && w2.playerSide < 0, "a side in a second war was taken");
            }

            // 6. Stepping back: the price, the towns open, the enemy keeps its grudge.
            aNow = a.PlayerGoodwill;
            int aLeft = Sides.After(a, -t.sideBackGoodwill);
            Expect(Sides.StepBack(comp, w1), "stepping back was refused");
            Expect(w1.playerSide == a.loadID && w1.playerSideUntil == SimClock.Now && !Sides.Standing(w1) && Sides.Current(comp) == null, "the fields after stepping back");
            Expect(a.PlayerGoodwill == aLeft, $"goodwill with the side left: {aNow} -> {a.PlayerGoodwill}, expected {aLeft}");
            Grievance left = GrudgeOnColony(comp, a);
            Expect(left != null && Mathf.Abs(left.amount - t.sideBackGrudge) < 0.01f && left.reason == "LW_Grudge_LeftSide".Translate().Resolve(), $"the left side's grudge: {left?.amount} '{left?.reason}'");
            Expect(GrudgeOnColony(comp, b) is { } kept && Mathf.Abs(kept.amount - t.sideGrudge) < 0.01f, "the enemy's grudge changed at the step back");
            Expect(!Sides.ShutTo(b) && (townB == null || townB.CanTradeNow == tradeBefore), "the enemy's towns are still shut after the step back");
            Expect(comp.chronicle.entries.Any(e => e.def == LWChronicleDefOf.LW_PlayerSteppedBack && e.causeId == w1.chronicleId && e.involvesPlayer), "the chronicle entry of the step back");
            Expect(Causes(comp.chronicle.entries.FindLast(e => e.def == LWChronicleDefOf.LW_PlayerSteppedBack), declared, took), "the Why? of the step back is not the declaration and the choice");
            Expect(Sides.RowText(w1).StartsWith("LW_Sides_RowUntil".Translate(a.Name, "").Resolve().TrimEnd()), "the row line after the step back: " + Sides.RowText(w1));
            Expect(!Sides.StepBack(comp, w1), "stepped back twice");
            Expect(!Sides.Take(comp, w1, b), "the other side was taken after the step back");

            // 7. The side ends with the war; the enemy's grudge stays, on its decay path.
            Diplomacy.EndWar(w1, "Side fixture end");
            Expect(!w1.Active && Sides.Current(comp) == null && !Sides.ShutTo(b) && !Sides.ShutTo(a), "something stands after the war ended");
            Expect(GrudgeOnColony(comp, b) is { amount: > 0f }, "the enemy's grudge went with the war (it should decay as grievances do)");
            Expect(Sides.RowText(w1) != null, "an ended war with a side has no row line");

            // 8. A rematch is a new war and a new choice: the other side this time, no leftover from the first.
            SetGoodwill(a, 10);
            SetGoodwill(b, 10);
            War w3 = Diplomacy.DeclareWar(comp, b, a, "Side fixture rematch");
            if (Precondition(w3 != null && w3 != w1 && w3.chronicleId >= 0, "the rematch went through"))
            {
                Expect(Sides.Qualifies(comp, w3) && w3.sideLetterId >= 0 && StandOptions(LetterOf(w3), a, b).Count == 2, "the rematch offers no choice");
                aNow = a.PlayerGoodwill;
                bNow = b.PlayerGoodwill;
                int aEnemy = Sides.After(a, -t.sideEnemyGoodwill), bSide = Sides.After(b, t.sideGoodwill);
                Expect(Sides.Take(comp, w3, b), "the other side of the rematch was refused");
                Expect(w3.playerSide == b.loadID && w1.playerSide == a.loadID && w1.playerSideUntil >= 0, "a leftover of the first war in the rematch");
                Expect(b.PlayerGoodwill == bSide && a.PlayerGoodwill == aEnemy, $"the rematch's goodwill: a {aNow} -> {a.PlayerGoodwill} (expected {aEnemy}), b {bNow} -> {b.PlayerGoodwill} (expected {bSide})");
                Grievance again = GrudgeOnColony(comp, a);
                Expect(again != null && Mathf.Abs(again.amount - (t.sideBackGrudge + t.sideGrudge)) < 0.01f && again.reason == "LW_Grudge_TookSide".Translate(b.Name).Resolve(), $"the rematch's grudge adds to the one of the step back: {again?.amount} '{again?.reason}'");
                Expect(Sides.ShutTo(a) && !Sides.ShutTo(b), "the rematch shuts the wrong people");
                if (townA != null) Expect(!townA.CanTradeNow && Sides.ShutReason(townA) != null, "the new enemy's town still trades");
                Diplomacy.EndWar(w3, "Side fixture end");
                Expect(Sides.Current(comp) == null && !Sides.ShutTo(a), "something stands after the rematch ended");
            }
            if (w2 != null) Expect(Sides.Qualifies(comp, w2), "the second war does not qualify once the colony stands nowhere");
            Log.Message("[LivingWorld:test] side: ask text:\n" + Sides.AskText(a, b));
            Repairs(comp, home, sa, sb);
        }
    }
}
