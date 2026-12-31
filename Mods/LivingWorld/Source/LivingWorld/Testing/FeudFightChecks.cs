using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;
using Verse.AI;
using Verse.AI.Group;

namespace LivingWorld.Testing
{
    /// <summary>
    /// Plan feud-fight: an avenger and five comrades storm the colony in <see cref="Rounds"/> staged fights in which nobody is hurt, and the slayer stands
    /// behind three nearer colonists. Counts how long the avenger's target is the slayer and at whom they really aim, with their comrades beside them for comparison.
    /// The feud must hold, alone and with Smarter Combat AI loaded, which must leave the avenger to us and lead their comrades. Alone, everybody's choice of a target
    /// is also taken from one state of the random numbers with and without our part in it: only a hunting avenger's may differ.
    /// </summary>
    internal static class FeudFightChecks
    {
        private const int Rounds = 8, Ticks = 1500, SampleEvery = 150, ShotEvery = 30;
        internal static bool Unhurt { get; private set; }

        internal static void Register()
        {
            if (AutoTest.Plan == "feud-fight") AutoTest.Checks.Add(Check);
        }

        private static IEnumerable<string> Check()
        {
            var problems = new List<string>();
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            Map map = Find.CurrentMap;
            bool other = ModsConfig.IsActive("smartercombatai.core");
            var choices = new Choices();
            int kept = 0, up = 0, led = 0, comradesLed = 0, aimedSlayer = 0, aimedOther = 0, comradesSlayer = 0, comradesOther = 0, played = 0;
            var missing = new List<string>();
            Unhurt = true;
            try
            {
                foreach (Settlement home in comp.activeSettlements.Select(s => s.Settlement).Where(s => s is { Spawned: true } && s.Faction.HostileTo(Faction.OfPlayer)
                    && s.Faction.def.humanlikeFaction).InRandomOrder().ToList())
                {
                    if (played == Rounds) break;
                    var people = new List<Pawn>();
                    Lord lord = null;
                    try
                    {
                        if (!CellFinder.TryFindRandomCellNear(map.Center, map, 40, c => Open(map, c, 6), out IntVec3 at)
                            || !CellFinder.TryFindRandomCellNear(at, map, 38, c => Open(map, c, 4) && c.DistanceTo(at) > 28f && map.reachability.CanReach(c, at, PathEndMode.OnCell, TraverseMode.NoPassClosedDoors), out IntVec3 from))
                        {
                            missing.Add("no open ground");
                            continue;
                        }
                        Mow(map, at, 9);
                        Mow(map, from, 5);
                        Vector3 away = (at - from).ToVector3().normalized, side = new Vector3(-away.z, 0f, away.x);
                        Pawn slayer = Arm(TestPeople.New(PawnKindDefOf.Colonist, Faction.OfPlayer));
                        comp.feudEnded.Remove(home.ID);
                        Figure avenger = slayer == null ? null : PrisonerChecks.Swear(home, slayer, 30f, out _);
                        if (avenger == null || Arm(avenger.pawn) == null)
                        {
                            missing.Add(slayer == null ? "no slayer who fights" : avenger == null ? "no oath" : "an avenger who does not fight");
                            continue;
                        }
                        if (Find.WorldPawns.Contains(avenger.pawn)) Find.WorldPawns.RemovePawn(avenger.pawn);
                        Place(slayer, map, at + (away * 5f).ToIntVec3(), people);
                        for (int i = -1; i <= 1; i++)
                            if (Arm(TestPeople.New(PawnKindDefOf.Colonist, Faction.OfPlayer)) is { } guard) Place(guard, map, at + (side * (i * 5f)).ToIntVec3(), people);
                        foreach (Pawn p in people) p.drafter.Drafted = true;
                        var raiders = new List<Pawn> { avenger.pawn };
                        for (int i = 0; i < 20 && raiders.Count < 6; i++)
                            if (Arm(TestPeople.New(home.Faction.RandomPawnKind(), home.Faction)) is { } comrade) raiders.Add(comrade);
                        foreach (Pawn p in raiders) Place(p, map, from, people);
                        lord = LordMaker.MakeNewLord(home.Faction, new LordJob_AssaultColony(home.Faction, canKidnap: false, canTimeoutOrFlee: false, canSteal: false), map, raiders);
                        if (!Feuds.Notify_AvengerArrived(avenger, lord)) { problems.Add($"feud fight: {avenger.name} does not hunt on arrival"); continue; }

                        int k = 0, h = 0, sight = 0, l = 0, s = 0, o = 0, cs = 0, co = 0, shots = 0;
                        for (int t = 0; t < Ticks; t++)
                        {
                            Find.TickManager.DoSingleTick();
                            if (other) Thread.Sleep(5); // it decides on threads of its own and expects the time between two ticks
                            if (avenger.pawn.mindState.enemyTarget == slayer) k++;
                            if (Feuds.Quarry(avenger.pawn) == slayer) h++;
                            if (avenger.pawn.CurrentEffectiveVerb?.CanHitTargetFrom(avenger.pawn.Position, slayer) == true) sight++;
                            if (other && Leads(avenger.pawn)) l++;
                            if (other && raiders.Any(p => p != avenger.pawn && Leads(p))) comradesLed++;
                            if (!other && t % SampleEvery == SampleEvery - 1) choices.Compare(raiders, avenger.pawn, slayer);
                            if (!other && t % ShotEvery == 0 && Stands(avenger.pawn) && Choices.Pick(avenger.pawn).Item1 == slayer) shots++;
                            foreach (Pawn p in raiders)
                            {
                                if (p.stances?.curStance is not Stance_Busy { verb: not null, focusTarg: { HasThing: true } aim }) continue;
                                if (p == avenger.pawn) { if (aim.Thing == slayer) s++; else o++; }
                                else if (aim.Thing == slayer) cs++;
                                else co++;
                            }
                        }
                        played++;
                        AutoTest.StillAtWork();
                        (kept, up, led, aimedSlayer, aimedOther, comradesSlayer, comradesOther) = (kept + k, up + Ticks, led + l, aimedSlayer + s, aimedOther + o, comradesSlayer + cs, comradesOther + co);
                        Log.Message($"[LivingWorld:test] feud fight {played}: {avenger.name} after {slayer.LabelShort}, target kept {k}/{Ticks}, hunting {h}, in sight {sight}, stood free to shoot in {shots} of {Ticks / ShotEvery} looks, led by the other mod {l}, aimed at the slayer {s} at others {o}; comrades {cs} and {co}; open={avenger.FeudOpen}"
                            + $" duty={avenger.pawn.mindState.duty?.def} job={avenger.pawn.CurJobDef} state={avenger.pawn.MentalStateDef} at={avenger.pawn.Position} slayer={slayer.Position} down={slayer.Downed} reach={avenger.pawn.CanReach(slayer, PathEndMode.Touch, Danger.Deadly)} target={avenger.pawn.mindState.enemyTarget} aim={avenger.pawn.TargetCurrentlyAimingAt} worn={avenger.pawn.CurrentEffectiveVerb?.FirstApparelPreventingShooting()}");
                        if (s == 0 && shots * ShotEvery >= Ticks / 5) problems.Add($"feud fight: {avenger.name} stood and could shoot at the slayer in {shots} looks and never aimed at them");
                        if (!avenger.FeudOpen) problems.Add($"feud fight: the oath of {avenger.name} did not outlast a fight without a wound");
                    }
                    finally
                    {
                        if (lord != null && map.lordManager.lords.Contains(lord)) map.lordManager.RemoveLord(lord);
                        foreach (Pawn p in people)
                        {
                            Feuds.Hunters.Remove(p);
                            if (p.Spawned) p.DeSpawn();
                        }
                    }
                }
                if (!other) problems.AddRange(Unseen(comp, map));
            }
            finally { Unhurt = false; }
            Log.Message($"[LivingWorld:test] feud fight total: rounds={played} other={other} kept={Share(kept, up)} led={Share(led, up)} avenger aims at the slayer={Share(aimedSlayer, aimedSlayer + aimedOther)} comrades={Share(comradesSlayer, comradesSlayer + comradesOther)}");
            if (played < Rounds) problems.Add($"feud fight: only {played} of {Rounds} fights could be staged ({string.Join(", ", missing.GroupBy(m => m).Select(g => g.Key + " " + g.Count()))})");
            if (aimedSlayer + aimedOther == 0) problems.Add("feud fight: no avenger ever aimed at anybody");
            if (aimedSlayer <= aimedOther) problems.Add($"feud fight: the avengers aimed at the slayer for {aimedSlayer} ticks and at others for {aimedOther}");
            if (other && led > 0) problems.Add($"feud fight: Smarter Combat AI led an avenger for {led} ticks");
            if (other && comradesLed == 0) problems.Add("feud fight: Smarter Combat AI is loaded and never led anybody of the raid");
            if (!other) problems.AddRange(choices.Problems());
            return problems;
        }

        /// <summary>
        /// Nobody but the avenger, the slayer and a guard on open ground, both in range and none of them in another's line of fire: the slayer is the target. While they cannot be seen the
        /// avenger fights the guard, and when they can be seen again they are the target again. All stand within five cells: from further away the game sends the avenger to cover first,
        /// a walk that can outlast the time that is counted. Everybody else is taken off the map meanwhile: some would fight the avenger hand to hand, others stand in the line of fire.
        /// </summary>
        private static IEnumerable<string> Unseen(LivingWorldComponent comp, Map map)
        {
            if (DefDatabase<HediffDef>.GetNamedSilentFail("PsychicInvisibility") is not { } unseen || !ModsConfig.RoyaltyActive && !ModsConfig.AnomalyActive)
            {
                Log.Message("[LivingWorld:test] feud fight unseen: SKIP nobody can be invisible without Royalty or Anomaly");
                yield break;
            }
            var people = new List<Pawn>();
            var away = new List<(Pawn pawn, IntVec3 cell)>();
            Lord lord = null;
            try
            {
                Settlement home = comp.activeSettlements.Select(s => s.Settlement).FirstOrDefault(s => s is { Spawned: true } && s.Faction.HostileTo(Faction.OfPlayer) && s.Faction.def.humanlikeFaction);
                if (home == null || !CellFinder.TryFindRandomCellNear(map.Center, map, 80, c => Open(map, c, 6), out IntVec3 at)) { yield return "feud fight unseen: no town or no open ground"; yield break; }
                Mow(map, at, 10);
                Pawn slayer = null, guard = null;
                Figure avenger = null;
                for (int i = 0; i < 20 && (slayer == null || guard == null); i++)
                {
                    Pawn p = Arm(TestPeople.New(PawnKindDefOf.Colonist, Faction.OfPlayer));
                    if (slayer == null) slayer = p;
                    else guard = p;
                }
                for (int i = 0; i < 20 && avenger == null; i++)
                {
                    comp.feudEnded.Remove(home.ID);
                    avenger = PrisonerChecks.Swear(home, slayer, 30f, out _);
                    if (avenger != null && Arm(avenger.pawn) == null) { WarbandChecks.DropWarlord(comp, avenger); avenger = null; }
                }
                if (guard == null || avenger == null) { yield return "feud fight unseen: nobody who fights could be made"; yield break; }
                if (Find.WorldPawns.Contains(avenger.pawn)) Find.WorldPawns.RemovePawn(avenger.pawn);
                slayer.equipment.DestroyAllEquipment(); // stands there and does nothing
                foreach ((Pawn p, IntVec3 cell) in new[] { (slayer, at + new IntVec3(2, 0, 3)), (guard, at + new IntVec3(2, 0, -3)), (avenger.pawn, at + new IntVec3(-1, 0, 0)) })
                {
                    GenSpawn.Spawn(p, cell, map);
                    people.Add(p);
                }
                slayer.drafter.Drafted = guard.drafter.Drafted = true;
                // Drugs before the fight and powers in it take their time too, and too much of a drug puts them to sleep.
                avenger.pawn.inventory?.DestroyAll();
                foreach (Ability power in avenger.pawn.abilities?.AllAbilitiesForReading.ToList() ?? [])
                {
                    if (power.UsesCharges) power.RemainingCharges = 0;
                    power.StartCooldown(GenDate.TicksPerDay);
                }
                Clear(); // before the lord, which gives the avenger their first job: a walk to one of the others would lead past the guard
                lord = LordMaker.MakeNewLord(home.Faction, new LordJob_AssaultColony(home.Faction, canKidnap: false, canTimeoutOrFlee: false, canSteal: false), map, new[] { avenger.pawn });
                if (!Feuds.Notify_AvengerArrived(avenger, lord)) { yield return $"feud fight unseen: {avenger.name} does not hunt on arrival"; yield break; }

                Hediff veil = null;
                foreach (string phase in new[] { "in the open", "unseen", "seen again" })
                {
                    if (phase == "unseen")
                    {
                        veil = slayer.health.AddHediff(unseen);
                        if (veil.TryGetComp<HediffComp_Disappears>() is { } end) end.ticksToDisappear = GenDate.TicksPerDay;
                    }
                    if (phase == "seen again") slayer.health.RemoveHediff(veil);
                    // The job they have at the change runs out first (at most 550 ticks).
                    int target = 0, others = 0, atSlayer = 0, atOther = 0, idle = 0;
                    for (int t = 0; t < 1500; t++)
                    {
                        if (t % 100 == 0) Clear();
                        Find.TickManager.DoSingleTick();
                        if (people.FirstOrDefault(p => !p.Spawned || p.Downed) is { } fallen)
                        {
                            yield return $"feud fight unseen, {phase}: {fallen.LabelShort} fell after {t} ticks though nobody can be hurt, the case shows nothing";
                            yield break;
                        }
                        if (t < 900) continue;
                        if (avenger.pawn.mindState.enemyTarget == slayer) target++;
                        else if (avenger.pawn.mindState.enemyTarget != null) others++;
                        if (avenger.pawn.stances?.curStance is not Stance_Busy { verb: not null, focusTarg: { HasThing: true } aim }) idle++;
                        else if (aim.Thing == slayer) atSlayer++;
                        else atOther++;
                    }
                    AutoTest.StillAtWork();
                    Log.Message($"[LivingWorld:test] feud fight unseen, {phase}: invisible={slayer.IsPsychologicallyInvisible()}, target the slayer {target} and another {others} of 600 ticks, aimed at the slayer {atSlayer}, at another {atOther}, at nobody {idle}; job={avenger.pawn.CurJobDef} at={avenger.pawn.Position}");
                    bool hidden = phase == "unseen";
                    if (slayer.IsPsychologicallyInvisible() != hidden) yield return $"feud fight unseen, {phase}: the slayer's invisibility is wrong, the case shows nothing";
                    if (hidden ? target > 0 || others == 0 || atSlayer > 0 || atOther == 0 : target == 0 || atSlayer <= atOther)
                        yield return $"feud fight unseen, {phase}: the avenger had the slayer as target for {target} ticks and another for {others}, and aimed at the slayer for {atSlayer} and at another for {atOther}";
                }
            }
            finally
            {
                if (lord != null && map.lordManager.lords.Contains(lord)) map.lordManager.RemoveLord(lord);
                foreach (Pawn p in people)
                {
                    Feuds.Hunters.Remove(p);
                    if (p.Spawned) p.DeSpawn();
                }
                foreach ((Pawn p, IntVec3 cell) in away)
                    if (!p.Destroyed && !p.Spawned) GenSpawn.Spawn(p, cell, map);
            }

            void Clear()
            {
                foreach (Pawn p in map.mapPawns.AllPawnsSpawned.Except(people).ToList())
                {
                    away.Add((p, p.Position));
                    p.DeSpawn();
                }
            }
        }

        /// <summary>Whether they stand and choose whom to shoot: on a walk, or hand to hand with somebody, the game does not ask.</summary>
        private static bool Stands(Pawn pawn) => pawn.CurJobDef == JobDefOf.Wait_Combat && !pawn.pather.Moving && pawn.stances.curStance is not Stance_Busy { verb.IsMeleeAttack: true };

        /// <summary>At whom the raiders would shoot from where they stand, with and without our part in the game's scores.</summary>
        private class Choices
        {
            private int asked, inSight, sworn, without, changed, plain, plainChanged;

            internal void Compare(List<Pawn> raiders, Pawn avenger, Pawn slayer)
            {
                List<Pawn> armed = raiders.Where(p => p.Spawned && !p.Downed && p.CurrentEffectiveVerb is { IsMeleeAttack: false }).ToList();
                var hunters = Feuds.Hunters.ToList();
                List<(Thing, int)> with = armed.Select(Pick).ToList(), noAvenger, untouched;
                Feuds.Hunters.Clear();
                try { noAvenger = armed.Select(Pick).ToList(); }
                finally { foreach (KeyValuePair<Pawn, Pawn> h in hunters) Feuds.Hunters[h.Key] = h.Value; }

                var harmony = new Harmony(LivingWorldStartup.HarmonyId);
                Type ours = typeof(Patch_AttackTargetFinder_GetShootingTargetScore_Feuds);
                harmony.Unpatch(AccessTools.Method(typeof(AttackTargetFinder), "GetShootingTargetScore"), AccessTools.Method(ours, "Postfix"));
                try { untouched = armed.Select(Pick).ToList(); }
                finally { harmony.CreateClassProcessor(ours).Patch(); }

                for (int i = 0; i < armed.Count; i++)
                {
                    plain++;
                    if (noAvenger[i] != untouched[i]) plainChanged++;
                    if (armed[i] != avenger)
                    {
                        if (with[i] != untouched[i]) changed++;
                        continue;
                    }
                    asked++;
                    if (armed[i].CurrentEffectiveVerb.CanHitTargetFrom(armed[i].Position, slayer)) inSight++;
                    if (with[i].Item1 == slayer) sworn++;
                    if (untouched[i].Item1 == slayer) without++;
                }
            }

            /// <summary>The search of a standing pawn (JobDriver_Wait), and the next random number after it.</summary>
            internal static (Thing, int) Pick(Pawn pawn)
            {
                Rand.PushState(Gen.HashCombineInt(pawn.thingIDNumber, Find.TickManager.TicksGame));
                try
                {
                    IAttackTarget target = AttackTargetFinder.BestShootTargetFromCurrentPosition(pawn, TargetScanFlags.NeedLOSToAll | TargetScanFlags.NeedThreat | TargetScanFlags.NeedAutoTargetable);
                    return (target?.Thing, Rand.Int);
                }
                finally { Rand.PopState(); }
            }

            internal IEnumerable<string> Problems()
            {
                Log.Message($"[LivingWorld:test] feud fight choices: the avenger asked {asked} times, the slayer in sight {inSight}, chosen {sworn}, without us {without}; comrades and raids without an avenger {plain}, changed {changed} and {plainChanged}");
                if (sworn <= without) yield return $"feud fight: an avenger chose the slayer {sworn} times, and {without} times without us";
                if (plain == 0 || changed + plainChanged > 0) yield return $"feud fight: of {plain} choices without an avenger, {plainChanged} came out differently, and {changed} of comrades";
            }
        }

        private static string Share(int part, int all) => all == 0 ? "none" : $"{100f * part / all:F1}% of {all}";

        private static bool Open(Map map, IntVec3 at, int radius) =>
            CellRect.CenteredOn(at, radius).Cells.All(c => c.InBounds(map) && c.WalkableByNormal(map) && c.GetEdifice(map) == null && !c.Fogged(map) && !c.Roofed(map));

        /// <summary>Trees and chunks would hide them from each other.</summary>
        private static void Mow(Map map, IntVec3 at, int radius)
        {
            foreach (IntVec3 c in CellRect.CenteredOn(at, radius).ClipInsideMap(map))
                foreach (Thing t in c.GetThingList(map).Where(t => t.def.category is ThingCategory.Plant or ThingCategory.Item).ToList()) t.Destroy();
        }

        private static void Place(Pawn pawn, Map map, IntVec3 near, List<Pawn> people)
        {
            CellFinder.TryFindRandomCellNear(near, map, 3, c => c.Standable(map) && c.GetFirstPawn(map) == null, out IntVec3 cell);
            GenSpawn.Spawn(pawn, cell, map);
            people.Add(pawn);
        }

        /// <summary>A rifle in hand and nothing on that keeps them from using it (a shield belt), or null for somebody who will not fight.</summary>
        private static Pawn Arm(Pawn pawn)
        {
            if (pawn?.equipment == null || pawn.WorkTagIsDisabled(WorkTags.Violent) || !pawn.DevelopmentalStage.Adult()) return null;
            pawn.equipment.DestroyAllEquipment();
            pawn.equipment.AddEquipment((ThingWithComps)ThingMaker.MakeThing(DefDatabase<ThingDef>.GetNamed("Gun_AssaultRifle")));
            while (pawn.equipment.PrimaryEq.PrimaryVerb.FirstApparelPreventingShooting() is { } worn) worn.Destroy();
            return pawn;
        }

        private static bool Leads(Pawn pawn)
        {
            Type brain = AccessTools.TypeByName("SmarterCombatAI.Control.BrainDirector");
            object director = AccessTools.Property(brain, "Instance").GetValue(null);
            foreach (object one in (IEnumerable)AccessTools.Property(brain, "ControlledPawns").GetValue(director))
                if (AccessTools.Property(one.GetType(), "Pawn").GetValue(one) == pawn) return true;
            return false;
        }
    }

    /// <summary>Plan feud-fight only: while its fights last nobody is hurt, so that every one of them has the same length.</summary>
    [HarmonyPatch(typeof(Pawn), nameof(Pawn.PreApplyDamage))]
    internal static class Patch_Pawn_PreApplyDamage_FeudFight
    {
        private static bool Prepare() => GenCommandLine.TryGetCommandLineArg("livingworld-plan", out string plan) && plan == "feud-fight";

        private static void Postfix(ref bool absorbed)
        {
            if (FeudFightChecks.Unhurt) absorbed = true;
        }
    }
}
