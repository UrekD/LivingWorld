using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;
using Verse.AI;
using static System.FormattableString;

namespace LivingWorld.Testing;

/// <summary>Where a caravan comes in on a help map: the roll and its places, and what each of them means for the fight.</summary>
internal static partial class ThreatMapChecks
{
    /// <summary>Everybody who comes in stands farther than this from every animal that stands, whichever side they come in on.</summary>
    private const int EntryRoom = 45;

    private static float FromPack(Map map, Pawn p) => Standing(map, Attacks).Select(a => a.Position.DistanceTo(p.Position)).DefaultIfEmpty(float.MaxValue).Min();

    /// <summary>1: seen from the middle of the town this cell lies where the pack struck; -1: on the other side.</summary>
    private static float Seen(IntVec3 x) => Vector3.Dot((x - Rec.rect.CenterCell).ToVector3().normalized, (Rec.pack - Rec.rect.CenterCell).ToVector3().normalized);

    private static IEnumerable<IntVec3> Edge(Map map) => CellRect.WholeMap(map).EdgeCells;

    /// <summary>A new caravan takes the button at the town: who of it stands on the map, and what the player was told.</summary>
    private static List<Pawn> Join(Map map, Caravan caravan, out List<string> said)
    {
        Listen();
        var before = new HashSet<Pawn>(Colonists(map));
        string join = "LW_Help_Gizmo_Open".Translate(Town.Label.Named("TOWN")).Resolve();
        Click(caravan.GetGizmos().OfType<Command_Action>().Single(g => g.defaultLabel == join));
        said = AccessTools.StaticFieldRefAccess<List<Message>>(typeof(Messages), "liveMessages").Select(m => m.text).ToList(); // the archive does not get it
        List<Pawn> came = Colonists(map).Where(p => !before.Contains(p)).ToList();
        foreach (Pawn p in came) p.drafter.FireAtWill = false;
        if (came.Count > 0) entries++;
        return came;
    }

    /// <summary>Each of them has a place of their own away from the pack, and the record names the side they stand on.</summary>
    private static void Placed(Map map, HelpSide on, List<Pawn> came, int count)
    {
        Expect(came.Count == count, $"{on}: {came.Count} of {count} came in");
        if (came.Count == 0) return;
        float off = came.Min(p => FromPack(map, p)), way = Seen(came[0].Position);
        Log.Message(Invariant($"{T}{id}: {on} became {Rec.side}, {came.Count} people, {off:F0} cells from the nearest animal, cosine {way:F2}"));
        Expect(on == HelpSide.Far || Rec.side <= on, $"{on} became {Rec.side}");
        Expect(off > EntryRoom, Invariant($"{on}: in {off:F0} cells from the pack"));
        Expect(came.Select(p => p.Position).Distinct().Count() == came.Count, $"{on}: two of them stand on one cell");
        Expect(Rec.side switch { HelpSide.Near => way > -0.2f, HelpSide.Side => Mathf.Abs(way) < 0.7f, _ => way < 0.2f }, Invariant($"{Rec.side} at a cosine of {way:F2}"));
    }

    private static void BackToSpot(Map map)
    {
        foreach (Pawn animal in Standing(map, Attacks)) Put(animal, CellFinder.RandomClosewalkCellNear(Rec.pack, map, 6));
    }

    /// <summary>The pack spreads out until none of these cells is far enough from it; it stands only where <paramref name="posts"/> says.</summary>
    private static void Cover(Map map, Predicate<IntVec3> cells, Predicate<IntVec3> posts)
    {
        BackToSpot(map);
        List<IntVec3> left = Edge(map).Where(x => x.Standable(map) && cells(x)).ToList(), stands = Edge(map).Where(x => x.Standable(map) && posts(x)).ToList();
        foreach (Pawn animal in Standing(map, Attacks))
        {
            if (left.Count == 0 || stands.Count == 0) break;
            IntVec3 post = stands.MaxBy(c => left.Count(x => x.InHorDistOf(c, EntryRoom - 1)));
            Put(animal, post);
            left.RemoveAll(x => x.InHorDistOf(post, EntryRoom - 1));
        }
        Expect(left.Count == 0, $"the pack holds all but {left.Count} cells of the edge: the next case shows nothing");
    }

    /// <summary>
    /// The odds, the same roll for the same caravan, the place and the message for each side, a second caravan kept off the pack wherever it stands, a country without a near place, a far side the
    /// pack holds, and an edge it holds altogether: then nobody goes in.
    /// </summary>
    private static IEnumerable<int> Entry()
    {
        ComeIn(null);
        const int rolls = 6000;
        int[] count = new int[3];
        for (int i = 0; i < rolls; i++)
        {
            var r = new HelpMap { threatId = i / 3, entries = i % 3 };
            HelpSide first = HelpMaps.Roll(r);
            count[(int)first]++;
            if (HelpMaps.Roll(r) != first) Expect(false, "the same caravan is rolled twice");
        }
        foreach (var (on, odds) in new[] { (HelpSide.Near, 1f / 2f), (HelpSide.Side, 1f / 3f), (HelpSide.Far, 1f / 6f) })
            Expect(Mathf.Abs((float)count[(int)on] / rolls - odds) < 0.03f, Invariant($"{on} in {count[(int)on]} of {rolls}, not {odds:P0}"));

        StageTown();
        ComeIn(HelpSide.Near);
        Map map = GoIn(0.1f, "Rat"); // many of them, to hold the edge with
        Quiet(map);
        foreach (HelpSide on in new[] { HelpSide.Near, HelpSide.Side, HelpSide.Far })
        {
            // The pack is where the last caravan came in: the next one has to keep off that place.
            Pawn last = Colonists(map).Last();
            foreach (Pawn animal in Standing(map, Attacks).Take(3)) Put(animal, CellFinder.RandomClosewalkCellNear(last.Position, map, 3));
            ComeIn(on);
            int came = Rec.entries;
            List<Pawn> next = Join(map, MakeCaravan(5), out List<string> said);
            Placed(map, on, next, 5);
            if (next.Count == 0) break;
            Expect(Rec.entries == came + 1, $"{on}: {Rec.entries - came} entries were counted");
            string word = ("LW_Help_Enter_" + Rec.side).Translate().RawText;
            Expect(said.Exists(m => Speaks(m, word)), $"{on}: no word of where they come in: {string.Join(" / ", said)}");
            yield return 1;
        }

        BackToSpot(map);
        ComeIn(HelpSide.Near);
        IntVec3 struck = Rec.pack;
        Rec.pack = Rec.rect.CenterCell; // no cell of the map lies towards it
        Expect(HelpMaps.TryEnter(MakeCaravan(1), Town) == null && Rec.side == HelpSide.Side, $"without a place near the fight they come in at {Rec.side}");
        entries++;
        Rec.pack = struck;
        foreach (Pawn p in Colonists(map)) p.drafter.FireAtWill = false;
        yield return 1;

        ComeIn(HelpSide.Far);
        Cover(map, x => Seen(x) < 0f, x => Seen(x) <= -0.4f);
        Placed(map, HelpSide.Far, Join(map, MakeCaravan(5), out _), 5);
        Expect(Rec.side != HelpSide.Far, "on a far side the pack holds they come in all the same");
        yield return 1;

        Cover(map, _ => true, _ => true);
        int people = Colonists(map).Count(), counted = Rec.entries;
        Caravan outside = MakeCaravan(3);
        List<Pawn> none = Join(map, outside, out List<string> told);
        string failed = "LW_Help_Failed".Translate().RawText;
        Expect(none.Count == 0 && Rec.entries == counted && Colonists(map).Count() == people && outside is { Destroyed: false, Spawned: true } && outside.PawnsListForReading.Count == 3 && told.Exists(m => Speaks(m, failed)),
            $"with the pack all along the edge {none.Count} came in, {Rec.entries - counted} entries were counted: {string.Join(" / ", told)}");
        BackToSpot(map);
        if (none.Count == 0) Placed(map, HelpSide.Far, Join(map, outside, out _), 3);
        yield return Save;
        foreach (int wait in GoHome(HelpResult.Left)) yield return wait;
    }

    /// <summary>A map whose edge is deep water has no way in: the first caravan stays outside, and the threat goes on as if nobody had come.</summary>
    private static IEnumerable<int> NoRoom()
    {
        StageTown();
        Caravan caravan = MakeCaravan(3);
        TownThreat threat = Pack(0.5f);
        var before = (threat.phase, threat.fightTick, threat.endTick);
        void Drown(Map map)
        {
            foreach (IntVec3 x in Edge(map)) map.terrainGrid.SetTerrain(x, TerrainDefOf.WaterDeep);
        }
        Turned(caravan, "no room", () => HelpMaps.TestPlacing = Drown, () => HelpMaps.TestPlacing = null);
        LongEventDrain.Drain(plan);
        Expect(caravan is { Destroyed: false } && caravan.PawnsListForReading.Count == 3, "not all of the caravan are outside");
        Expect(Rec == null && !threat.visited && (threat.phase, threat.fightTick, threat.endTick) == before, "a record or a visit is left, or the threat is not as before");
        if (HelpedMap is { } left) Current.Game.DeinitAndRemoveMap(left, false);
        Comp.lw_helpMaps = null;
        Tidy();
        yield return HelpMaps.CountInterval;
    }

    /// <summary>The side the next caravan is rolled is the same after a load, and it comes in by it.</summary>
    private static IEnumerable<int> NextRoll()
    {
        Map map = Still(0.1f);
        ComeIn(null);
        for (int i = 0; i < 2; i++)
        {
            HelpSide next = HelpMaps.Roll(Rec);
            yield return Save;
            map = HelpedMap;
            HelpSide after = HelpMaps.Roll(Rec);
            Expect(HelpMaps.TestSide == null && after == next, $"the next caravan was rolled {next}, and after the load {after}");
            Placed(map, next, Join(map, MakeCaravan(3), out _), 3);
            yield return 1;
        }
        foreach (int wait in GoHome(HelpResult.Left)) yield return wait;
    }

    /// <summary>The pack the three of <see cref="Entrance"/> meet: the fight, the record and what was placed by them.</summary>
    private static (int threat, int record, string animal, int count, IntVec3 spot) met;

    /// <summary>
    /// The same pack at the same town, met from each side by three people who do as a player would: up to the animals, and shoot what they can hit. How long until the first of them can, whether the
    /// pack has them before the town's people have a part in it, and their share of the damage. -livingworld-entrance-runs=N plays N towns.
    /// </summary>
    private static IEnumerable<int> Entrance()
    {
        int runs = GenCommandLine.TryGetCommandLineArg("livingworld-entrance-runs", out string given) && int.TryParse(given, out int n) ? n : 1;
        int start = turn;
        for (int run = 0; run < runs; run++)
            for (int k = 0; k < 3; k++)
            {
                var on = (HelpSide)((run + k) % 3);
                turn = start + run;
                StageTown();
                ComeIn(on);
                if (k == 0) met = default;
                foreach (int wait in Meet(on, run)) yield return wait;
            }
    }

    /// <summary>The animals, their number and where they struck are those of the first of the three.</summary>
    private static Map SamePack(int run)
    {
        Rand.PushState(Gen.HashCombineInt(townId, run));
        try
        {
            TownThreat threat = Pack(0.1f, met.animal == null ? -1 : met.threat); // before its fight begins: the sides are rolled from the number
            if (met.animal != null) threat.animal = met.animal;
            HelpMaps.TestPlacing = _ => Rec.id = met.animal == null ? Rec.id : met.record;
            HelpMaps.TestPack = met.animal == null ? null : (met.count, met.spot); // the same town does not always get the same defenders, and they set the number
            Map map = Enter(threat, MakeCaravan(3), Life.garrison, 0.1f);
            var now = (Rec.threatId, Rec.id, Rec.animal, Rec.attackers.Count, Rec.pack);
            if (met.animal == null) met = now;
            Expect(now == met, $"the pack is {now}, for the first of the three it was {met}");
            return map;
        }
        finally
        {
            HelpMaps.TestPlacing = null;
            HelpMaps.TestPack = null;
            Rand.PopState();
        }
    }

    private static IEnumerable<int> Meet(HelpSide on, int run)
    {
        Map map = SamePack(run);
        HelpMap r = Rec;
        List<Pawn> ours = Colonists(map).ToList();
        int pack = Standing(map, Attacks).Count, entered = Now, shot = -1, bitten = -1, town = -1, most = 0;
        float off = ours.Min(p => FromPack(map, p));
        Expect(off > EntryRoom, Invariant($"{on}: in {off:F0} cells from the pack"));
        foreach (Pawn p in ours) p.drafter.FireAtWill = true;
        while (r.result == HelpResult.Open && Now - entered < 6 * Hour)
        {
            List<Pawn> animals = Standing(map, Attacks);
            if (animals.Count == 0) break;
            if (town < 0 && (r.damageByTown > 0f || Standing(map, Defends).Exists(Hurt))) town = Now - entered;
            if (bitten < 0 && ours.Exists(Hurt)) bitten = Now - entered;
            if (town < 0) most = Mathf.Max(most, animals.Count(AimsAtUs));
            foreach (Pawn p in ours.Where(p => p is { Spawned: true, Downed: false, Drafted: true }))
            {
                Verb gun = p.equipment?.PrimaryEq?.PrimaryVerb;
                bool hits = gun != null && animals.Exists(a => gun.CanHitTarget(a));
                if (hits && shot < 0) shot = Now - entered;
                if (hits)
                {
                    if (p.CurJobDef == JobDefOf.Goto) p.jobs.StartJob(JobMaker.MakeJob(JobDefOf.Wait_Combat), JobCondition.InterruptForced);
                }
                else if ((Now - entered) % 60 < 10 && animals.Where(a => p.CanReach(a, PathEndMode.Touch, Danger.Deadly)).OrderBy(a => a.Position.DistanceToSquared(p.Position)).FirstOrDefault() is { } nearest)
                    p.jobs.StartJob(JobMaker.MakeJob(JobDefOf.Goto, nearest.Position), JobCondition.InterruptForced);
            }
            yield return 10;
        }
        bool alone = bitten >= 0 && (town < 0 || bitten < town);
        float all = r.damageByColony + r.damageByTown;
        Log.Message(Invariant($"{T}{id}: MEET {run} {on} came in {r.side}; {pack} {r.animal} at {r.pack}, {off:F0} cells off; can shoot after {shot}, bitten after {bitten}, the town's part after {town}; alone={alone}, {most} of the pack on them before the town; share {(all > 0f ? r.damageByColony / all : 0f):P0} of {all:F0}; {r.result} after {Now - entered}"));
        Expect(shot >= 0 || Now - entered < 6 * Hour, $"{on}: nobody came within range of the pack"); // the town can be done with a weak one before they are there
        foreach (Pawn p in Colonists(map)) p.drafter.FireAtWill = false;
        yield return 2 * HelpMaps.CountInterval;
        Expect(r.result != HelpResult.Betrayed, $"{on}: the help became a betrayal");
        foreach (int wait in GoHome(r.result == HelpResult.Open ? HelpResult.Left : r.result)) yield return wait;
    }
}
