using System;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Verse;
using Verse.AI.Group;

namespace LivingWorld.Testing
{
    /// <summary>
    /// Red/green for the hook guard: with a hook taken off by hand the loss is visible in the game's own answer, the guard notices, re-applies
    /// that hook once and leaves it alone afterwards, also on its own schedule during the run. The hook is really gone here; whether re-applying also cures a jump the runtime dropped is the tier probe's to show ("race HEAL").
    /// </summary>
    internal static class HookGuardChecks
    {
        private const string Tag = "[LivingWorld:test] hook-guard";
        private const string FigureReason = "LivingWorldFigure";

        internal static void Register()
        {
            if (AutoTest.Plan != "normal") return;
            AutoTest.Hourly.Add(Hourly);
            AutoTest.Checks.Add(Final);
        }

        // On real ticks, once, by hour of the clean-up interval (15000 ticks): the redress hook goes at 10000, the keep hook at 12500, each has to be
        // back an hour later. Nobody calls the guard here but the game.
        private static readonly (HookGuard.Hook hook, int hour)[] Staged = { (HookGuard.Redress, 4), (HookGuard.Keep, 5) };
        private static readonly List<string> StagedProblems = new List<string>();
        private static int stagedNext, stagedRepairsBefore;
        private static HookGuard.Hook stagedOff;

        private static void Hourly()
        {
            JudgeStaged();
            int ticks = Find.TickManager.TicksGame;
            if (stagedNext >= Staged.Length || ticks % GenDate.TicksPerHour != 0 || ticks / GenDate.TicksPerHour % 6 != Staged[stagedNext].hour) return;
            if (LivingWorldComponent.Instance == null || SimClock.InHistory || Find.WorldPawns.AllPawnsAlive.Count == 0) return;
            stagedOff = Staged[stagedNext++].hook;
            stagedRepairsBefore = stagedOff.repairs;
            stagedOff.repairs = 0;
            stagedOff.TakeOff(new Harmony(LivingWorldStartup.HarmonyId));
            Log.Message($"{Tag}: {stagedOff.Name} taken off at tick {ticks}, the guard has an hour; the SILENT HOOK line that follows is made by the test");
        }

        private static void JudgeStaged()
        {
            if (stagedOff == null) return;
            bool back = On(stagedOff);
            if (!back || stagedOff.repairs != 1)
                StagedProblems.Add($"{Tag}: {stagedOff.Name}, taken off during the run, was {(back ? "" : "not ")}back an hour later after {stagedOff.repairs} repairs (want 1)");
            if (!back) stagedOff.PutOn(new Harmony(LivingWorldStartup.HarmonyId));
            Forget(stagedOff, stagedRepairsBefore);
            stagedOff = null;
        }

        /// <summary>The repairs the test caused do not count: neither for the hook's limit nor for the summary.</summary>
        private static void Forget(HookGuard.Hook hook, int repairsBefore)
        {
            HookGuard.Repairs -= hook.repairs;
            hook.repairs = repairsBefore;
        }

        private static IEnumerable<string> Final()
        {
            var problems = new List<string>();
            void Expect(bool ok, string text) { if (!ok) problems.Add($"{Tag}: {text}"); }
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            if (comp == null) return problems;
            JudgeStaged();
            problems.AddRange(StagedProblems);
            Expect(stagedNext == Staged.Length, $"only {stagedNext} of {Staged.Length} hooks were taken off during the run, it was too short");
            // The switch silences RemoveLord for the whole run: its repairs are wanted there.
            int organic = HookGuard.Repairs - (SilentLordHook.Enabled ? HookGuard.LordGone.repairs : 0);
            Expect(organic == 0, $"{organic} repair(s) of hooks nobody had taken off (want hookRepairs=0, see the SILENT HOOK lines of the run)");
            Log.Message($"{Tag}: {HookGuard.Repairs} hook(s) went silent during the run; the SILENT HOOK lines below are made by the test");

            List<Pawn> Kept() => comp.figures.Select(f => f.pawn).Where(p => p != null && !p.Discarded && Find.WorldPawns.Contains(p) && Reason(p) == FigureReason).ToList();
            List<Pawn> figures = Kept();
            // A world without such a figure gets travellers of its own; one in four is also kept by the game's own draw.
            for (int i = 0; i < 8 && !figures.Any(p => !Rand.ChanceSeeded(0.25f, p.thingIDNumber ^ 0x3A73ECFD)); i++)
            {
                Settlement town = comp.activeSettlements.FirstOrDefault(s => s.Active && s.Settlement.Faction is { IsPlayer: false, Hidden: false } f && f.def.humanlikeFaction)?.Settlement;
                if (town == null) break;
                Pawn made = CommissionChecks.NewPawn(town.Faction);
                Find.WorldPawns.PassToWorld(made);
                Figures.Register(made, FigureRole.Traveller, town);
                figures = Kept();
            }
            // Preferably one whom the game's own draw of random humanlikes would not keep (WorldPawnGC.AccumulatePawnGCData).
            Pawn kept = figures.FirstOrDefault(p => !Rand.ChanceSeeded(0.25f, p.thingIDNumber ^ 0x3A73ECFD)) ?? figures.FirstOrDefault();
            if (kept == null) Expect(false, "no figure among the world pawns is kept by our hook alone, the test saw nothing");
            else
            {
                int before = HookGuard.Repairs;
                Expect(HookGuard.CheckFigureHooks(comp) && HookGuard.Repairs == before, $"working hooks were re-applied {HookGuard.Repairs - before} times or not asked");
                WithHookOff(HookGuard.Keep, () =>
                {
                    Expect(Reason(kept) == null, "without the hook the figure still has a reason to be kept (the setup)");
                    HookGuard.CheckFigureHooks(comp);
                    Expect(HookGuard.Repairs == before + 1, $"the missing keep hook gave {HookGuard.Repairs - before} repairs (want 1)");
                    Expect(Reason(kept) == FigureReason, "the figure is not kept again after the repair");
                });
                before = HookGuard.Repairs;
                WithHookOff(HookGuard.Redress, () =>
                {
                    HookGuard.CheckFigureHooks(comp);
                    Expect(HookGuard.Repairs == before + 1, $"the missing redress hook gave {HookGuard.Repairs - before} repairs (want 1)");
                    Expect(On(HookGuard.Redress), "the redress hook is not back after the repair");
                    HookGuard.CheckFigureHooks(comp);
                    Expect(HookGuard.Repairs == before + 1, "a hook just re-applied did not answer the next question");
                });
                RestartedPass(comp, kept, Expect);
            }

            Map home = Find.AnyPlayerHomeMap;
            if (home == null || SilentLordHook.Enabled)
            {
                Log.Message($"{Tag}: RemoveLord part skipped ({(home == null ? "no home map" : "the hook is silenced by the switch")})");
                return problems;
            }
            int lordsBefore = HookGuard.Repairs;
            HookGuard.AfterSweep(0); // forget what was heard before
            WithHookOff(HookGuard.LordGone, () =>
            {
                RemoveEmptyGroup(home);
                Expect(!HookGuard.LordHeard, "RemoveLord was heard without the hook (the setup)");
                HookGuard.AfterSweep(1);
                Expect(HookGuard.Repairs == lordsBefore + 1, $"the missing RemoveLord hook gave {HookGuard.Repairs - lordsBefore} repairs (want 1)");
                RemoveEmptyGroup(home);
                Expect(HookGuard.LordHeard, "RemoveLord is not heard after the repair");
                HookGuard.AfterSweep(1);
                Expect(HookGuard.Repairs == lordsBefore + 1, "a RemoveLord hook that was heard was re-applied");
            });
            Exits(comp, home, Expect);
            return problems;
        }

        /// <summary>
        /// The keep hook goes after a clean-up pass has begun, and a cancel makes the pass begin again without it: the guard must notice at that start,
        /// not before the next pass. Every other world pawn is held by force meanwhile, so the pass can discard nobody but the figure.
        /// </summary>
        private static void RestartedPass(LivingWorldComponent comp, Pawn kept, Action<bool, string> expect)
        {
            WorldPawnGC gc = Find.WorldPawns.gc;
            var last = AccessTools.FieldRefAccess<WorldPawnGC, int>("lastSuccessfulGCTick");
            var rate = AccessTools.FieldRefAccess<WorldPawnGC, int>("currentGCRate");
            int lastBefore = last(gc), rateBefore = rate(gc);
            HashSet<Pawn> forced = Find.WorldPawns.ForcefullyKeptPawns;
            List<Pawn> added = Find.WorldPawns.AllPawnsAliveOrDead.Where(p => p != kept && forced.Add(p)).ToList();
            void Tick()
            {
                gc.WorldPawnGCTick();
                HookGuard.Tick(comp, 1); // 1: none of the fixed intervals
            }
            try
            {
                gc.CancelGCPass();
                last(gc) = -1; // a pass is due
                rate(gc) = 1;
                int before = HookGuard.Repairs;
                Tick();
                expect(last(gc) < 0 && HookGuard.Repairs == before, $"the pass ended at its first step or a working hook was re-applied ({HookGuard.Repairs - before} repairs, the setup)");
                WithHookOff(HookGuard.Keep, () =>
                {
                    gc.CancelGCPass();
                    for (int i = 2 * Find.WorldPawns.AllPawnsAliveOrDead.Count + 100; i > 0 && last(gc) < 0; i--) Tick();
                    expect(last(gc) >= 0, "the restarted pass did not end (the setup)");
                    expect(HookGuard.Repairs == before + 1, $"the keep hook lost before a restart of the pass gave {HookGuard.Repairs - before} repairs (want 1)");
                    expect(!kept.Discarded && Find.WorldPawns.Contains(kept), "the restarted pass discarded the figure");
                });
            }
            finally
            {
                forced.ExceptWith(added);
                gc.CancelGCPass();
                last(gc) = lastBefore;
                rate(gc) = rateBefore;
            }
        }

        /// <summary>Raiders who leave while the lord's hook is off are counted by the second witness, the last one before the group is settled; a hook that works, or a pawn lost another way, is no sign.</summary>
        private static void Exits(LivingWorldComponent comp, Map home, Action<bool, string> expect)
        {
            Settlement town = comp.activeSettlements.FirstOrDefault(x => x.Active && x.Settlement.Faction.HostileTo(Faction.OfPlayer))?.Settlement;
            if (town == null)
            {
                expect(false, "no hostile town, the test of the exits saw nothing");
                return;
            }
            Faction f = town.Faction;
            LivingWorldSettings settings = LivingWorldMod.Stored;
            var old = (Bridge.Scope, settings.worldParties, settings.raidsAsWarBands, settings.maxParties, Bridge.StatReturns, Bridge.ObserveVisitReturn);
            var made = new List<Pawn>();
            var raidLords = new List<Lord>();
            var returned = new List<WorldParty>();
            (Lord lord, IncidentContext ctx) Raiders()
            {
                PawnKindDef kind = f.def.basicMemberKind ?? f.RandomPawnKind();
                var pawns = new List<Pawn>();
                for (int i = 0; i < 2; i++)
                {
                    Pawn p = PawnGenerator.GeneratePawn(new PawnGenerationRequest(kind, f, forceGenerateNewPawn: true, canGeneratePawnRelations: false));
                    made.Add(p);
                    GenSpawn.Spawn(p, CellFinder.RandomClosewalkCellNear(home.Center, home, 8), home);
                    pawns.Add(p);
                }
                Lord lord = LordMaker.MakeNewLord(f, new LordJob_DefendPoint(home.Center), home, pawns);
                return (lord, Bridge.ContextOf(lord));
            }
            // With raidLords the removal only waits for a share that never comes: nothing is settled.
            IncidentContext Scope(bool settles) => new IncidentContext
            {
                kind = ContextKind.Raid, originId = town.ID, originName = town.Label, factionId = f.loadID, partyId = town.ID, strengthPaid = 200f,
                raidShareAssigned = settles, raidLords = settles ? null : new List<(IncidentContext, Lord)>(),
            };
            BridgeChecks.Isolation isolation = BridgeChecks.Isolation.Take(home, new[] { f });
            try
            {
                settings.worldParties = settings.raidsAsWarBands = true;
                settings.maxParties = int.MaxValue;
                Bridge.ObserveVisitReturn = (_, party) => returned.Add(party);
                int before = HookGuard.Repairs;
                WithHookOff(HookGuard.PawnLost, () =>
                {
                    Bridge.Scope = Scope(settles: true);
                    (Lord lord, IncidentContext ctx) = Raiders();
                    float power = lord.ownedPawns.Sum(p => p.kindDef.combatPower);
                    foreach (Pawn p in lord.ownedPawns.ToArray()) p.ExitMap(false, Rot4.Invalid);
                    expect(ctx.pawnsExited == 2 && Math.Abs(ctx.exitedPower - power) < 0.1f, $"without the hook {ctx.pawnsExited} of 2 raiders with power {ctx.exitedPower:F0} of {power:F0} were counted as gone home");
                    if (PartyBudget.CanMake(LWPartyDefOf.LW_Raiders))
                        expect(returned.Count == 1 && Math.Abs(returned[0].strength - power) < 0.1f, $"without the hook {returned.Count} parties went home (want 1, with both raiders)");
                    else Log.Message($"{Tag}: no party can be made, the way home of the raiders was not seen");
                    HookGuard.Tick(comp, 1);
                    expect(HookGuard.Repairs == before + 1 && On(HookGuard.PawnLost), $"the missing Notify_PawnLost hook gave {HookGuard.Repairs - before} repairs (want 1) or is not back");

                    Bridge.Scope = Scope(settles: false);
                    (lord, ctx) = Raiders();
                    foreach (Pawn p in lord.ownedPawns.ToArray()) p.ExitMap(false, Rot4.Invalid);
                    HookGuard.Tick(comp, 1);
                    expect(ctx.pawnsExited == 2 && HookGuard.Repairs == before + 1, $"with the hook back {ctx.pawnsExited} of 2 raiders were counted, {HookGuard.Repairs - before} repairs (want 1)");
                });
                before = HookGuard.Repairs;
                WithHookOff(HookGuard.PawnLost, () =>
                {
                    Bridge.Scope = Scope(settles: false);
                    (Lord lord, IncidentContext ctx) = Raiders();
                    foreach (Pawn p in lord.ownedPawns.ToArray())
                    {
                        lord.Notify_PawnLost(p, PawnLostCondition.Vanished);
                        p.Destroy();
                    }
                    HookGuard.Tick(comp, 1);
                    expect(ctx.pawnsExited == 0 && HookGuard.Repairs == before, $"raiders who vanished were taken for {ctx.pawnsExited} exits, {HookGuard.Repairs - before} repairs (want 0)");
                });

                // A raid's own worker calls the witness after MakeNewLord has returned, never on a tick.
                Bridge.Scope = Scope(settles: false);
                int raidBefore = HookGuard.Repairs;
                int lordsBefore = HookGuard.BeforeRaid(home);
                WithHookOff(HookGuard.RaidLord, () =>
                {
                    raidLords.Add(Raiders().lord);
                    expect(Bridge.Scope.raidLords.Count == 0, "without the hook the raid lord was still observed (the setup)");
                    HookGuard.AfterRaid(home, lordsBefore);
                    expect(HookGuard.Repairs == raidBefore + 1 && On(HookGuard.RaidLord), $"the missing MakeNewLord hook gave {HookGuard.Repairs - raidBefore} repairs (want 1) or is not back");
                });
                Bridge.Scope = Scope(settles: false);
                raidBefore = HookGuard.Repairs;
                lordsBefore = HookGuard.BeforeRaid(home);
                var (heardLord, heardContext) = Raiders();
                raidLords.Add(heardLord);
                expect(heardContext != null && Bridge.Scope.raidLords.Count == 1, "the working raid hook did not attribute the lord (the setup)");
                HookGuard.AfterRaid(home, lordsBefore);
                HookGuard.AfterRaid(home, home.lordManager.lords.Count); // no new lord: proves nothing
                expect(HookGuard.Repairs == raidBefore && HookGuard.LordMadeHeard, $"a raid lord heard by the hook caused {HookGuard.Repairs - raidBefore} repairs (want 0)");
            }
            catch (Exception e)
            {
                expect(false, "the test of the exits threw " + e);
            }
            finally
            {
                (Bridge.Scope, settings.worldParties, settings.raidsAsWarBands, settings.maxParties, Bridge.StatReturns, Bridge.ObserveVisitReturn) = old;
                foreach (WorldParty party in returned)
                    if (!party.Destroyed) party.Disband();
                foreach (Lord lord in raidLords)
                    if (home.lordManager.lords.Contains(lord)) home.lordManager.RemoveLord(lord);
                foreach (Pawn p in made)
                {
                    if (p.Spawned) p.Destroy();
                    if (Find.WorldPawns.Contains(p)) Find.WorldPawns.RemoveAndDiscardPawnViaGC(p);
                }
                string touched = isolation.Restore();
                if (touched != null) expect(false, "the test of the exits left something behind: " + touched);
            }
        }

        private static string Reason(Pawn p) => (string)HookGuard.Keep.Target.Invoke(Find.WorldPawns.gc, new object[] { p });

        private static bool On(HookGuard.Hook hook)
        {
            MethodInfo ours = hook.Ours;
            Patches patches = Harmony.GetPatchInfo(hook.Target);
            return patches != null && patches.Prefixes.Concat(patches.Postfixes).Any(p => p.PatchMethod == ours);
        }

        /// <summary>The checks after this one need the hook, whatever happens in here.</summary>
        internal static void WithHookOff(HookGuard.Hook hook, Action test)
        {
            var harmony = new Harmony(LivingWorldStartup.HarmonyId);
            int repairs = hook.repairs;
            hook.repairs = 0;
            hook.TakeOff(harmony);
            try
            {
                test();
            }
            finally
            {
                if (!On(hook)) hook.PutOn(harmony);
                Forget(hook, repairs);
            }
        }

        /// <summary>A group without pawns, of the player's faction: no context is ever made for it.</summary>
        private static void RemoveEmptyGroup(Map map)
        {
            Lord lord = LordMaker.MakeNewLord(Faction.OfPlayer, new LordJob_ExitMapBest(), map);
            map.lordManager.RemoveLord(lord);
        }
    }
}
