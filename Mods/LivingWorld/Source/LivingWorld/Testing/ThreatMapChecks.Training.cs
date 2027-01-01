using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Verse;
using Verse.AI;

namespace LivingWorld.Testing;

/// <summary>Training in a helped town, shot by shot: what the shooter did when the round left the gun says what it is, not what they do when it lands.</summary>
internal static partial class ThreatMapChecks
{
    /// <summary>The first thing of the town somebody can stand beside and hit a few times.</summary>
    private static Building TrainedOn(Map map, Faction faction) => map.listerThings.GetThingsOfType<Building>().Where(b => b.Faction == faction && b is not (Building_Turret or Building_Door) && b.def.useHitPoints
        && b.HitPoints >= 140 && GenAdj.CellsAdjacentCardinal(b).Any(x => x.InBounds(map) && x.Standable(map))).OrderBy(b => b.thingIDNumber).FirstOrDefault() ?? throw new InvalidOperationException("the town has nothing to train on");

    private static IEnumerable<int> TrainingShots()
    {
        ThingDef round = new[] { "Bullet_BoltActionRifle" }.Select(DefDatabase<ThingDef>.GetNamedSilentFail).Concat(DefDatabase<ThingDef>.AllDefsListForReading)
            .FirstOrDefault(d => d?.thingClass == typeof(Bullet) && d.projectile?.damageDef == DamageDefOf.Bullet);
        if (round == null)
        {
            Log.Message($"{T}{id}: another mod makes every bullet its own: nothing to shoot with, skipped");
            yield break;
        }
        Map map = Still(0.1f);
        Faction faction = Town.Faction;
        Pawn by = Colonists(map).First();
        Building dummy = TrainedOn(map, faction);
        Put(by, GenAdj.CellsAdjacentCardinal(dummy).First(x => x.InBounds(map) && x.Standable(map)));
        // Jobs of other mods about the dummy, in which nothing happens by itself: a pastime, one the game knows nothing about, and work that asks for shooting or does not.
        JobDef Def(string name, JoyKindDef joy = null) => new JobDef { defName = name, driverClass = typeof(AtTheTarget), reportString = "standing there.", joyKind = joy };
        JobDef pastime = Def("LW_Test_Pastime", DefDatabase<JoyKindDef>.GetNamed("Gaming_Dexterity")), unknown = Def("LW_Test_Unknown"), work = Def("LW_Test_Work");
        WorkGiverDef shooting = new WorkGiverDef { defName = "LW_Test_Shooting", workType = WorkTypeDefOf.Hunting }, hauling = new WorkGiverDef { defName = "LW_Test_Hauling", workType = WorkTypeDefOf.Hauling };
        void Start(Pawn who, Thing on, JobDef def, WorkGiverDef giver = null, bool ordered = false)
        {
            AccessTools.Field(typeof(Pawn_JobTracker), "jobsGivenThisTick").SetValue(who.jobs, 0); // all cases in one tick: the game takes ten jobs in it for a fault
            who.drafter.Drafted = false;
            who.playerSettings.hostilityResponse = HostilityResponseMode.Ignore;
            Job job = JobMaker.MakeJob(def, on);
            (job.workGiverDef, job.playerForced, job.verbToUse) = (giver, ordered, ordered ? who.equipment?.PrimaryEq?.PrimaryVerb : null);
            who.jobs.StartJob(job, JobCondition.InterruptForced);
            if (who.CurJobDef != def) throw new InvalidOperationException($"{who} does {who.CurJobDef?.defName ?? "nothing"}, not {def.defName}");
        }
        // Three cells off nothing gets in its way. Held: it stays at the muzzle until the scene lets it land.
        Thing Shot(Pawn who, Thing at, Thing meant = null, bool held = true)
        {
            IntVec3 from = at.Position + new IntVec3(at.Position.x < at.Map.Center.x ? 3 : -3, 0, 0);
            var shot = (Projectile)GenSpawn.Spawn(round, from, at.Map);
            shot.Launch(who, from.ToVector3Shifted(), at, meant ?? at, meant == null ? ProjectileHitFlags.IntendedTarget : ProjectileHitFlags.All);
            if (held) Ticks(shot, 5000);
            return shot;
        }
        void Ticks(Thing shot, int left) => AccessTools.Field(typeof(Projectile), "ticksToImpact").SetValue(shot, left);
        void Land(Thing shot)
        {
            Ticks(shot, 1);
            AccessTools.Method(typeof(Projectile), "TickInterval").Invoke(shot, [1]);
            if (!shot.Destroyed) throw new InvalidOperationException("the shot did not land");
        }
        void Case(string what, bool free, Thing on, Action harm)
        {
            Faction of = on.Faction;
            SetGoodwill(of, 50);
            on.HitPoints = on.MaxHitPoints;
            int before = of.PlayerGoodwill;
            harm();
            int paid = before - of.PlayerGoodwill;
            Expect(on.HitPoints < on.MaxHitPoints, $"{what}: nothing was hit, the case shows nothing");
            Expect(free ? paid == 0 : paid > 0, $"{what} costs {paid}");
            on.HitPoints = on.MaxHitPoints;
        }
        Building Wall(Map on, IntVec3 near, Faction of)
        {
            if (!CellFinder.TryFindRandomCellNear(near, on, 15, x => x.Standable(on) && x.GetEdifice(on) == null && x.GetFirstPawn(on) == null, out IntVec3 cell)) throw new InvalidOperationException("no room for a wall");
            Thing wall = ThingMaker.MakeThing(ThingDefOf.Wall, ThingDefOf.Steel);
            wall.SetFaction(of);
            return (Building)GenSpawn.Spawn(wall, cell, on);
        }
        void Blow() => Strike(by, dummy, 5f, DamageDefOf.Blunt);
        void Ends() => by.jobs.EndCurrentJob(JobCondition.InterruptForced);

        Case("a training shot", true, dummy, () =>
        {
            Start(by, dummy, pastime);
            Land(Shot(by, dummy));
        });
        Case("a shot of training work", true, dummy, () =>
        {
            Start(by, dummy, work, shooting);
            Land(Shot(by, dummy));
        });
        Case("a blow of training work", true, dummy, Blow);
        Ends();
        Case("a training shot that lands after the job", true, dummy, () =>
        {
            Start(by, dummy, pastime);
            Thing shot = Shot(by, dummy);
            Ends();
            Land(shot);
        });
        Case("an ordered shot that lands on who trains by then", false, dummy, () =>
        {
            by.drafter.Drafted = true;
            Thing shot = Shot(by, dummy);
            Start(by, dummy, pastime);
            Land(shot);
        });
        Case("a shot before the training that lands in it", false, dummy, () =>
        {
            Ends();
            Thing shot = Shot(by, dummy);
            Start(by, dummy, pastime);
            Land(shot);
        });
        Case("a shot in a job nobody knows", false, dummy, () =>
        {
            Start(by, dummy, unknown);
            Land(Shot(by, dummy));
        });
        Case("a blow in a job nobody knows", false, dummy, Blow);
        Case("a shot in work that asks for no shooting", false, dummy, () =>
        {
            Start(by, dummy, work, hauling);
            Land(Shot(by, dummy));
        });
        Case("a blow in work that asks for no fighting", false, dummy, Blow);
        Case("an ordered shot that calls itself a pastime", false, dummy, () =>
        {
            Start(by, dummy, pastime, ordered: true);
            Land(Shot(by, dummy));
        });
        Case("an ordered blow that calls itself a pastime", false, dummy, Blow);

        // Only the town's own things, and only those of this town.
        Faction third = Find.FactionManager.AllFactionsVisible.FirstOrDefault(f => f != faction && !f.IsPlayer && !f.temporary && !f.factionHostileOnHarmByPlayer && f.def.humanlikeFaction && f != Faction.OfEmpire && f.HasGoodwill
            && !f.def.PermanentlyHostileTo(Faction.OfPlayer.def));
        var walls = new List<Thing>();
        Building beside = Wall(map, dummy.Position, faction);
        walls.Add(beside);
        Case("a training shot that strikes the wall beside it", true, beside, () =>
        {
            Start(by, dummy, pastime);
            Land(Shot(by, beside, meant: dummy));
        });
        if (third == null) Log.Message($"{T}{id}: no third faction in this world, that case is skipped");
        else
        {
            FactionRelation with = third.RelationWith(Faction.OfPlayer);
            (int goodwill, FactionRelationKind kind) = (with.baseGoodwill, with.kind);
            Building theirs = Wall(map, dummy.Position, third);
            walls.Add(theirs);
            Case("a training shot at a third faction's wall", false, theirs, () =>
            {
                Start(by, theirs, pastime);
                Land(Shot(by, theirs));
            });
            Case("a training blow at a third faction's wall", false, theirs, () => Strike(by, theirs, 5f, DamageDefOf.Blunt));
            Ends();
            SetGoodwill(third, goodwill, kind);
        }
        if (Find.AnyPlayerHomeMap is { } home)
        {
            Building away = Wall(home, home.Center, faction);
            walls.Add(away);
            Pawn there = TestPeople.New(PawnKindDefOf.Colonist, Faction.OfPlayer);
            GenSpawn.Spawn(there, CellFinder.RandomClosewalkCellNear(away.Position, home, 4), home);
            Case("a training shot at the town's wall on the colony's own map", false, away, () =>
            {
                Start(there, away, pastime);
                Land(Shot(there, away));
            });
            there.Destroy();
        }
        else Expect(false, "no home map: that case shows nothing");
        foreach (Thing wall in walls) wall.Destroy();

        // On the map of a town visited in peace there is no record.
        List<HelpMap> open = Comp.lw_helpMaps;
        Comp.lw_helpMaps = null;
        try
        {
            Case("a training shot on a visit in peace", true, dummy, () =>
            {
                Start(by, dummy, pastime);
                Land(Shot(by, dummy));
            });
            Case("a shot in a job nobody knows on a visit in peace", false, dummy, () =>
            {
                Start(by, dummy, unknown);
                Land(Shot(by, dummy));
            });
        }
        finally { Comp.lw_helpMaps = open; }

        // In the game's own time, and over a save.
        SetGoodwill(faction, 50);
        int goodwillNow = faction.PlayerGoodwill;
        Start(by, dummy, pastime);
        Shot(by, dummy, held: false);
        Ends();
        yield return 60;
        Expect(dummy.HitPoints < dummy.MaxHitPoints && faction.PlayerGoodwill == goodwillNow, $"a training shot on its own way, after the job, took {dummy.MaxHitPoints - dummy.HitPoints} and costs {goodwillNow - faction.PlayerGoodwill}");
        dummy.HitPoints = dummy.MaxHitPoints;
        Start(by, dummy, pastime);
        int trained = Shot(by, dummy).thingIDNumber;
        by.drafter.Drafted = true;
        int ordered = Shot(by, dummy).thingIDNumber, dummyId = dummy.thingIDNumber, shooter = by.thingIDNumber;
        by.drafter.Drafted = false;
        yield return Save;
        (map, faction) = (HelpedMap, Town.Faction);
        by = Colonists(map).First(p => p.thingIDNumber == shooter);
        dummy = map.listerThings.GetThingsOfType<Building>().First(b => b.thingIDNumber == dummyId);
        Thing Flying(int one) => map.listerThings.AllThings.FirstOrDefault(t => t.thingIDNumber == one) ?? throw new InvalidOperationException("a shot did not come through the load");
        Case("a training shot that lands after a load", true, dummy, () => Land(Flying(trained)));
        Case("an ordered shot that lands after a load, on who trains by then", false, dummy, () =>
        {
            Start(by, dummy, pastime);
            Land(Flying(ordered));
        });
        Ends();
        Expect(Comp.lw_trainingShots == null, "a shot that landed is still written down as training");
        Expect(Rec is { result: HelpResult.Open, forgiven: 0 }, $"after the training it is {Rec.result}, {Rec.forgiven} was let go");
        SetGoodwill(faction, 60);
        foreach (int w in GoHome(HelpResult.Left)) yield return w;
    }

    private sealed class AtTheTarget : JobDriver
    {
        public override bool TryMakePreToilReservations(bool errorOnFailed) => true;

        protected override IEnumerable<Toil> MakeNewToils()
        {
            Toil stand = ToilMaker.MakeToil();
            stand.defaultCompleteMode = ToilCompleteMode.Never;
            yield return stand;
        }
    }
}
