using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Xml;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace LivingWorld.Testing
{
    /// <summary>
    /// Compat wave D, the half that is not Combat Extended or World Tech Level (specs/compat-wave-d.md, "Tests"): the upstream filters for Combat Extended's headless errors and KCSG's
    /// link road (u9 to u18), the conflict notice (x1 to x5), Trader Ships (o1, o2), DPA's Analyzer.xml (d1, d2) and RimHUD's value (r1, r2); Mercenaries For Me (m1 to m12) has a file of its own. The groups rw, ts, perf and mfm are required when
    /// their mods are active. Names start with Dw so they never meet the other half's.
    /// </summary>
    public static partial class CompatChecks
    {
        private const string DwNoVisitor = "no pawn of a simulated faction with a home town";

        static partial void WaveDGroupsE2(Action<string, bool, string> group)
        {
            group("rw", DwActive("myszsoda.rimwar") || DwActive("torann.rimwar"), "Rim War not active");
            group("ts", DwActive("ioiqq.traderships.continued"), "Trader Ships (continued) not active");
            group("perf", DwActive("dubwise.dubsperformanceanalyzer.steam") && DwActive("jaxe.rimhud"), "DPA and RimHUD are not both active");
            group("pillage", DwActive(PillageCompat.PackageId), "VFE Medieval 2 not active");
            group("mfm", DwActive(MercenariesCompat.PackageId), "Mercenaries For Me not active");
            group("hospitality", DwActive("orion.hospitality"), "Hospitality not active");
            group("settlers", DwActive("oskarpotocki.vanillafactionsexpanded.settlersmodule"), "VFE Settlers not active");
        }

        static partial void WaveDCasesE2(List<(string group, string name, Func<string> body)> cases)
        {
            for (int n = 9; n <= 18; n++)
            {
                int u = n;
                cases.Add(("everywhere", "u" + u, () => DwU(u)));
            }
            cases.Add(("everywhere", "x1", DwX1));
            cases.Add(("everywhere", "x2", DwX2));
            cases.Add(("everywhere", "x3", DwX3));
            cases.Add(("everywhere", "x5", DwX5));
            cases.Add(("everywhere", "o1", DwO1));
            cases.Add(("everywhere", "d1", DwD1));
            cases.Add(("everywhere", "r1", DwR1));
            cases.Add(("rw", "x4", DwX4));
            cases.Add(("ts", "o2", DwO2));
            cases.Add(("perf", "d2", DwD2));
            cases.Add(("perf", "r2", DwR2));
            cases.Add(("hospitality", "guests", KnownGuests));
            cases.Add(("everywhere", "hunt", WarrantHunt));
            cases.Add(("everywhere", "dismiss", DismissGroup));
            cases.Add(("settlers", "fee", ProtectionFee));
            MfmCases(cases);
            PillageCases(cases);
        }

        /// <summary>r1 skips only when the world has no town to make a visitor of.</summary>
        static partial void WaveDSkipE2(string name, string skip, ref bool allowed)
        {
            if (name == "r1" && skip == DwNoVisitor) allowed = true;
        }

        private static bool DwActive(string packageId) => ModLister.GetActiveModWithIdentifier(packageId, ignorePostfix: true) != null;

        // ---- u9 to u18: the upstream filters of Combat Extended (no GPU) and KCSG's link road ----

        // What the counting postfix sees: Environment.StackTrace's format, the postfix on top, then Log.Error's patched method, then the callers.
        private static string DwStack(params string[] frames) =>
            string.Join("\n ", new[] { "LivingWorld.Testing.Patch_Log_Error_Count.Postfix(String text)", ".Verse.Log.Error_Patch1(String text)" }.Concat(frames).Select(f => "at " + f));

        private const string DwReadbackText = "Combat Extended :: AsyncGPUReadback failed for Pig_east";
        private static readonly string[] DwReadbackFrames =
        {
            "CombatExtended.BoundsInjector+<>c__DisplayClass8_1.<Inject>b__0(AsyncGPUReadbackRequest request)",
            "UnityEngine.Rendering.AsyncGPUReadback.Request(Texture src, Int32 mipIndex, Action`1 callback)",
            "CombatExtended.BoundsInjector.Inject()",
            "Verse.LongEventHandler.UpdateCurrentSynchronousEvent(Boolean& sceneChanged)",
            "Verse.LongEventHandler.LongEventsUpdate(Boolean& sceneChanged)",
            ".Verse.Root.Update_Patch1(Root this)",
            "Verse.Root_Entry.Update()",
        };

        // The think tree's job package (ce-normal.log:28028): the text without the log's own stack; every frame of the exception is CE's or vanilla's.
        private const string DwJobText =
            "Exception in Verse.AI.ThinkNode_Priority TryIssueJobPackage: System.Exception: BoundMap(,)\n" +
            " ---> System.Exception: Combat Extended :: CropVertical error while cropping Textures/Things/Plant/TreePine/TreePineA_side\n" +
            " ---> System.Exception: Combat Extended :: Texture 'TreePineA' was not cached. This is a bug - texture should have been collected in CollectTextures.\n" +
            "[Ref 7C8B90B3]\n" +
            "   at CombatExtended.BoundsInjector.ExtractBounds(Graphic graphic, GraphicType type)\n" +
            "   --- End of inner exception stack trace ---\n" +
            "[Ref 08D579B8]\n" +
            "   at CombatExtended.BoundsInjector.ExtractBounds(Graphic graphic, GraphicType type)\n" +
            "   at CombatExtended.BoundsInjector.<>c__DisplayClass4_0.<ExtractBoundCollection>b__0(Graphic x)\n" +
            "   at System.Linq.Enumerable.ArraySelectIterator`2.MoveNext()\n" +
            "   at System.Linq.Enumerable.Average[TSource,TSelector,TAccumulator,TResult](IEnumerable`1 source, Func`2 selector)\n" +
            "   at System.Linq.Enumerable.Average[TSource](IEnumerable`1 source, Func`2 selector)\n" +
            "   at CombatExtended.BoundsInjector.ExtractBoundCollection(Graphic_Collection graphic, GraphicType type)\n" +
            "   at CombatExtended.BoundsInjector.ExtractBounds(Graphic graphic, GraphicType type)\n" +
            "   at CombatExtended.BoundsInjector.BoundMap(Graphic graphic, GraphicType type)\n" +
            "   --- End of inner exception stack trace ---\n" +
            "[Ref FDB5B174]\n" +
            "   at CombatExtended.BoundsInjector.BoundMap(Graphic graphic, GraphicType type)\n" +
            "   at CombatExtended.BoundsInjector.ForPlant(Plant plant)\n" +
            "   at CombatExtended.CollisionVertical.CalculateHeightRange(Thing thing, FloatRange& heightRange, Single& shotHeight)\n" +
            "   at CombatExtended.CollisionVertical..ctor(Thing thing)\n" +
            "   at CombatExtended.CE_Utility.GetBoundsFor(Thing thing)\n" +
            "   at CombatExtended.LightingTracker.HighestCoverAt(IntVec3 position)\n" +
            "   at CombatExtended.Verb_LaunchProjectileCE.<>c__DisplayClass127_1.<CanHitCellFromCellIgnoringRange>b__0(IntVec3 cell)\n" +
            "   at CombatExtended.Verb_LaunchProjectileCE.CanHitCellFromCellIgnoringRange(Vector3 shotSource, IntVec3 targetLoc, Thing targetThing)\n" +
            "   at CombatExtended.Verb_LaunchProjectileCE.CanHitFromCellIgnoringRange(Vector3 shotSource, LocalTargetInfo targ, IntVec3& goodDest)\n" +
            "   at CombatExtended.Verb_LaunchProjectileCE.TryFindCEShootLineFromTo(IntVec3 root, LocalTargetInfo targ, ShootLine& resultingLine, Vector3& targetPos)\n" +
            "   at CombatExtended.Verb_LaunchProjectileCE.CanHitTargetFrom(IntVec3 root, LocalTargetInfo targ, String& report)\n" +
            "   at CombatExtended.Verb_LaunchProjectileCE.CanHitTargetFrom(IntVec3 root, LocalTargetInfo targ)\n" +
            "   at CombatExtended.Verb_ShootCE.CanHitTargetFrom(IntVec3 root, LocalTargetInfo targ)\n" +
            "   at Verse.AI.CastPositionFinder.EvaluateCell(IntVec3 c)\n" +
            "   at Verse.AI.CastPositionFinder.TryFindCastPosition(CastPositionRequest newReq, IntVec3& dest)\n" +
            "   at RimWorld.JobGiver_AIFightEnemies.TryFindShootingPosition(Pawn pawn, IntVec3& dest, Verb verbToUse)\n" +
            "   at RimWorld.JobGiver_AIFightEnemy.TryGiveJob(Pawn pawn)\n" +
            "   at Verse.AI.ThinkNode_JobGiver.TryIssueJobPackage(Pawn pawn, JobIssueParams jobParams)\n" +
            "   at Verse.AI.ThinkNode_Priority.TryIssueJobPackage(Pawn pawn, JobIssueParams jobParams)\n";

        // A target check from Wait_Combat can reach the same missing headless texture as the think tree.
        private static void DwWaitCombat()
        {
            const string driver = "Verse.AI.JobDriver_Wait.CheckForAutoAttack()";
            int start = DwJobText.IndexOf("System.Exception:", StringComparison.Ordinal);
            string text = "Exception in JobDriver tick for pawn Test driver=JobDriver_Wait (toilIndex=0) driver.job=(Wait_Combat (Job_42) Giver = JobGiver_AIDefendPoint [workGiverDef: null])\n"
                + DwJobText.Substring(start, DwJobText.IndexOf("   at Verse.AI.CastPositionFinder", StringComparison.Ordinal) - start)
                + "   at " + driver + "\n   at Verse.AI.JobDriver.DriverTickInterval(Int32 delta)\n";
            string stack = DwStack(new[] { "Verse.AI.JobUtility.TryStartErrorRecoverJob(Pawn pawn, String message, Exception exception, JobDriver concreteDriver)",
                "Verse.AI.JobDriver.DriverTickInterval(Int32 delta)" }.Concat(DwHarnessFrames).ToArray());
            void Ours(string message, string trace, string why) =>
                WChk("u16", AutoTest.UpstreamReason(message, trace) == null, "mistook " + why + " for CE's bounds failure");
            AutoTest.CeHeadless = false;
            Ours(text, stack, "a run without a failed readback");
            AutoTest.CeHeadless = true;
            WChk("u16", AutoTest.UpstreamReason(text, stack) == DwBoundsReason, "CE's missing texture in Wait_Combat counts against the mod");
            Ours(text, DwStack(DwHarnessFrames), "an unrelated caller");
            Ours(text, stack + "\n at LivingWorld.Sieges.End()", "a call from the mod");
            Ours(DwEdit("u16", text, driver, "LivingWorld.Bridge.ExecuteRaid()"), stack, "an exception in the mod");
            Ours(DwEdit("u16", text, driver, "Verse.AI.JobDriver_Wait.InitAction()"), stack, "another job failure");
            Ours(DwEdit("u16", text, "was not cached.", "was invalid."), stack, "a different CE exception");
        }

        // A bullet's tick (ce-normal.log:30971).
        private const string DwBulletText =
            "Exception ticking Bullet_303British_HP9248 (at (3, 0, 81)): System.Exception: BoundMap(,)\n" +
            " ---> System.Exception: Combat Extended :: CropVertical error while cropping Textures/Things/Plant/TreePine_Immature/TreePineImmature_side\n" +
            " ---> System.Exception: Combat Extended :: Texture 'TreePineImmature' was not cached. This is a bug - texture should have been collected in CollectTextures.\n" +
            "[Ref 7C8B90B3]\n" +
            "   at CombatExtended.BoundsInjector.ExtractBounds(Graphic graphic, GraphicType type)\n" +
            "   --- End of inner exception stack trace ---\n" +
            "[Ref 08D579B8]\n" +
            "   at CombatExtended.BoundsInjector.ExtractBounds(Graphic graphic, GraphicType type)\n" +
            "   at CombatExtended.BoundsInjector.<>c__DisplayClass4_0.<ExtractBoundCollection>b__0(Graphic x)\n" +
            "   at System.Linq.Enumerable.ArraySelectIterator`2.MoveNext()\n" +
            "   at System.Linq.Enumerable.Average[TSource,TSelector,TAccumulator,TResult](IEnumerable`1 source, Func`2 selector)\n" +
            "   at System.Linq.Enumerable.Average[TSource](IEnumerable`1 source, Func`2 selector)\n" +
            "   at CombatExtended.BoundsInjector.ExtractBoundCollection(Graphic_Collection graphic, GraphicType type)\n" +
            "   at CombatExtended.BoundsInjector.ExtractBounds(Graphic graphic, GraphicType type)\n" +
            "   at CombatExtended.BoundsInjector.BoundMap(Graphic graphic, GraphicType type)\n" +
            "   --- End of inner exception stack trace ---\n" +
            "[Ref CE2162DA]\n" +
            "   at CombatExtended.BoundsInjector.BoundMap(Graphic graphic, GraphicType type)\n" +
            "   at CombatExtended.BoundsInjector.ForPlant(Plant plant)\n" +
            "   at CombatExtended.CollisionVertical.CalculateHeightRange(Thing thing, FloatRange& heightRange, Single& shotHeight)\n" +
            "   at CombatExtended.CollisionVertical..ctor(Thing thing)\n" +
            "   at CombatExtended.CE_Utility.GetBoundsFor(Thing thing)\n" +
            "   at CombatExtended.LightingTracker.HighestCoverAt(IntVec3 position)\n" +
            "   at CombatExtended.ProjectileCE.CheckCellForCollision(IntVec3 cell)\n" +
            "   at CombatExtended.ProjectileCE.CheckForCollisionBetween()\n" +
            "   at CombatExtended.ProjectileCE.Tick()\n" +
            "   at Verse.Thing.DoTick()\n" +
            "   at Verse.TickList.Tick()\n";

        // The start-up pass over the pawn kinds, on a pool thread (ce-normal.log:15011).
        private const string DwParallelText =
            "Error in ParallelForEach(): System.Exception: Pig.lifeStages[0].bodyGraphicData\n" +
            " ---> System.Exception: BoundMap(,)\n" +
            " ---> System.Exception: Combat Extended :: CropVertical error while cropping Textures/Things/Pawn/Animal/Pig/Pig_side\n" +
            " ---> System.Exception: Combat Extended :: Texture 'Pig_east' was not cached. This is a bug - texture should have been collected in CollectTextures.\n" +
            "[Ref 7C8B90B3]\n" +
            "   at CombatExtended.BoundsInjector.ExtractBounds(Graphic graphic, GraphicType type)\n" +
            "   --- End of inner exception stack trace ---\n" +
            "[Ref 32B5D413]\n" +
            "   at CombatExtended.BoundsInjector.ExtractBounds(Graphic graphic, GraphicType type)\n" +
            "   at CombatExtended.BoundsInjector.BoundMap(Graphic graphic, GraphicType type)\n" +
            "   --- End of inner exception stack trace ---\n" +
            "[Ref EC38B96D]\n" +
            "   at CombatExtended.BoundsInjector.BoundMap(Graphic graphic, GraphicType type)\n" +
            "   at CombatExtended.BoundsInjector.InjectPawnKinds(PawnKindDef pawnKindDef)\n" +
            "   --- End of inner exception stack trace ---\n" +
            "[Ref 23096186]\n" +
            "   at CombatExtended.BoundsInjector.InjectPawnKinds(PawnKindDef pawnKindDef)\n" +
            "   at Verse.GenThreading.<>c__DisplayClass7_1`1.<ParallelForEach>b__0(Object _)\n";

        // The lines Harmony prints under a patched frame of the job giver (ce-normal.log:28508); only the last one is ours.
        private const string DwCePatchLines =
            "    - TRANSPILER CombatExtended.HarmonyCE: Verse.AI.AttackTargetFinder.BestAttackTarget <- IEnumerable`1 CombatExtended.HarmonyCE.Harmony_AttackTargetFinder+Harmony_AttackTargetFinder_BestAttackTarget:Transpiler(IEnumerable`1 instructions)\n" +
            "    - PREFIX CombatExtended.HarmonyCE: Verse.AI.AttackTargetFinder.BestAttackTarget <- Void CombatExtended.HarmonyCE.Harmony_AttackTargetFinder+Harmony_AttackTargetFinder_BestAttackTarget:Prefix(IAttackTargetSearcher searcher)\n";
        private const string DwFeudsPatchLine = "    - POSTFIX UrekD.LivingWorld: RimWorld.JobGiver_AIFightEnemy.UpdateEnemyTarget <- Void LivingWorld.Patch_AIFightEnemy_UpdateEnemyTarget_Feuds:Postfix(Pawn pawn)\n";

        // The job package logged from the raid arrival of a war band: the callers above the catch are ours.
        private static readonly string[] DwJobFrames =
        {
            "Verse.AI.ThinkNode_Priority.TryIssueJobPackage(Pawn pawn, JobIssueParams jobParams)",
            "Verse.AI.Pawn_JobTracker.TryFindAndStartJob()",
            "RimWorld.LordToil_AssaultColony.UpdateAllDuties()",
            "Verse.AI.Group.Lord.GotoToil(LordToil newLordToil)",
            ".Verse.AI.Group.LordMaker.MakeNewLord_Patch1(Faction faction, LordJob lordJob, Map map, IEnumerable`1 startingPawns)",
            "RimWorld.RaidStrategyWorker.MakeLords(IncidentParms parms, List`1 pawns)",
            "RimWorld.IncidentWorker_Raid.TryExecuteWorker(IncidentParms parms)",
            "LivingWorld.Bridge.ExecuteRaid(WorldParty p, IncidentWorker_RaidEnemy_LW worker, IncidentParms parms)",
            "LivingWorld.Bridge.ExecuteDeferred(WorldParty p, ContextKind kind, DeferredOutcome& outcome)",
            "LivingWorld.WorldParty.TickInterval(Int32 delta)",
        };
        // Harness only: the tick driver the game's tick runs under, the run's update, and the counting postfix (DwStack puts it on top).
        private static readonly string[] DwHarnessFrames =
        {
            "Verse.TickManager.DoSingleTick()",
            "LivingWorld.Testing.AutoTest.TickFrame()",
            "LivingWorld.Testing.AutoTest.RunTicks()",
            "LivingWorld.Testing.AutoTest.Update()",
            "LivingWorld.Testing.Patch_Root_Update_AutoTest.Postfix()",
        };
        private static readonly string[] DwTickFrames = new[] { "Verse.TickList.Tick()" }.Concat(DwHarnessFrames).ToArray();
        private static readonly string[] DwPoolFrames =
        {
            "Verse.GenThreading+<>c__DisplayClass7_1`1.<ParallelForEach>b__0(Object _)",
            "System.Threading.QueueUserWorkItemCallback.Execute()",
            "System.Threading.ThreadPoolWorkQueue.Dispatch()",
            "System.Threading.Thread.StartCallback()",
        };

        // ce-normal.log:11100-11107's text (the road of a settlement with fewer than three doors; the message line cut after faction=..., custom=null).
        private const string DwKcsgRoadText =
            "Error while resolving symbol \"kcsg_generateroad\" with params=rect=(44,43,115,114), faction=Free town of Iracom, custom=null\n" +
            "\n" +
            "Exception: System.OverflowException: Arithmetic operation resulted in an overflow.\n" +
            "[Ref 003D18CE]\n" +
            "   at KCSG.SettlementGenUtils.Delaunay..ctor(List`1 doors)\n" +
            "   at KCSG.SymbolResolver_GenerateRoad.Resolve(ResolveParams rp)\n" +
            "   at RimWorld.BaseGen.BaseGen.Resolve(Element toResolve)\n" +
            "   at RimWorld.BaseGen.BaseGen.Generate()\n";

        private const string DwReadbackReason = "CE headless texture readback", DwBoundsReason = "CE bounds cache (headless)", DwRoadReason = "KCSG link road (too few doors)";

        /// <summary>The text with <paramref name="what"/> replaced: a fixture whose edit changed nothing is a problem, never a pass of the case that edits it.</summary>
        private static string DwEdit(string c, string text, string what, string with)
        {
            WChk(c, text.Contains(what), $"fixture: the text holds no '{what}' to change");
            return text.Replace(what, with);
        }

        /// <summary>u9 to u18: the predicates that tell Combat Extended's headless errors and KCSG's link road from ours, by the exact frames, lines and stacks (no game state but <see cref="AutoTest.CeHeadless"/>, set and restored).</summary>
        private static string DwU(int n)
        {
            bool headless = AutoTest.CeHeadless;
            string r;
            try
            {
                switch (n)
                {
                    case 9:
                        AutoTest.CeHeadless = false;
                        r = AutoTest.UpstreamReason(DwReadbackText, DwStack(DwReadbackFrames));
                        WChk("u9", r == DwReadbackReason, $"CE's failed texture readback reads '{r ?? "ours"}'");
                        WChk("u9", !AutoTest.CeHeadless, "the reason function itself set CeHeadless (the counting postfix does)");
                        WChk("u9", AutoTest.CeText(DwReadbackText) && AutoTest.CeText(DwJobText) && !AutoTest.CeText("Could not get new name"), "the pre-check misreads CE's texts");
                        break;
                    case 10:
                        r = AutoTest.UpstreamReason(DwReadbackText, DwStack(DwReadbackFrames.Take(3).Concat(new[] { "LivingWorld.Systems.X()" }).Concat(DwReadbackFrames.Skip(3)).ToArray()));
                        WChk("u10", r == null, $"the readback error logged under a gameplay frame of ours reads '{r}'");
                        break;
                    case 11:
                        AutoTest.CeHeadless = true;
                        r = AutoTest.UpstreamReason(DwJobText, DwStack(DwJobFrames.Concat(DwHarnessFrames).ToArray()));
                        WChk("u11", r == DwBoundsReason, $"CE's bounds failure under the job package, in a run that saw the readback fail, reads '{r ?? "ours"}'");
                        string caller = AutoTest.UpstreamCaller(DwStack(DwJobFrames.Concat(DwHarnessFrames).ToArray()));
                        WChk("u11", caller == "LivingWorld.Bridge.ExecuteRaid", $"the caller of the job package's error reads '{caller ?? "none"}', expected LivingWorld.Bridge.ExecuteRaid");
                        caller = AutoTest.UpstreamCaller(DwStack(DwHarnessFrames));
                        WChk("u11", caller == null, $"a stack of the harness only has the caller '{caller}'");
                        break;
                    case 12:
                        AutoTest.CeHeadless = false;
                        r = AutoTest.UpstreamReason(DwJobText, DwStack(DwJobFrames.Concat(DwHarnessFrames).ToArray()));
                        WChk("u12", r == null, $"CE's bounds failure in a run that never saw the readback fail reads '{r}'");
                        break;
                    case 13:
                        AutoTest.CeHeadless = true;
                        r = AutoTest.UpstreamReason(DwEdit("u13", DwJobText, "   at CombatExtended.BoundsInjector.ForPlant(Plant plant)\n",
                            "   at CombatExtended.BoundsInjector.ForPlant(Plant plant)\n   at LivingWorld.Bridge.ExecuteRaid(WorldParty p, IncidentWorker_RaidEnemy_LW worker, IncidentParms parms)\n"), DwStack(DwJobFrames));
                        WChk("u13", r == null, $"CE's bounds failure with a frame of ours inside its exception reads '{r}'");
                        break;
                    case 14:
                        AutoTest.CeHeadless = true;
                        string stack = DwStack(DwJobFrames);
                        r = AutoTest.UpstreamReason(DwJobText + DwCePatchLines + DwFeudsPatchLine, stack);
                        WChk("u14", r == DwBoundsReason, $"the failure with CE's patch lines and our Feuds postfix line reads '{r ?? "ours"}'");
                        foreach (string kind in new[] { "PREFIX", "TRANSPILER", "FINALIZER" })
                        {
                            r = AutoTest.UpstreamReason(DwJobText + DwCePatchLines + DwEdit("u14", DwFeudsPatchLine, "POSTFIX", kind), stack);
                            WChk("u14", r == null, $"the failure with a {kind} line of ours reads '{r}'");
                        }
                        break;
                    case 15:
                        AutoTest.CeHeadless = true;
                        r = AutoTest.UpstreamReason(DwEdit("u15", DwJobText, " ---> System.Exception: Combat Extended :: Texture 'TreePineA' was not cached. This is a bug - texture should have been collected in CollectTextures.\n",
                            " ---> System.NullReferenceException: Object reference not set to an instance of an object.\n"), DwStack(DwJobFrames));
                        WChk("u15", r == null, $"CE's bounds failure whose innermost exception is a null reference reads '{r}'");
                        break;
                    case 16:
                        DwWaitCombat();
                        AutoTest.CeHeadless = true;
                        r = AutoTest.UpstreamReason(DwBulletText, DwStack(DwTickFrames));
                        WChk("u16", r == DwBoundsReason, $"a bullet's bounds failure under the harness's tick driver reads '{r ?? "ours"}'");
                        r = AutoTest.UpstreamReason(DwBulletText, DwStack(new[] { "LivingWorld.Sieges.End(Settlement town, SiegeEnd how)" }.Concat(DwTickFrames).ToArray()));
                        WChk("u16", r == null, $"a bullet's bounds failure under Sieges.End reads '{r}'");
                        r = AutoTest.UpstreamReason(DwParallelText, DwStack(DwPoolFrames));
                        WChk("u16", r == DwBoundsReason, $"the start-up pass's failure on a pool thread reads '{r ?? "ours"}'");
                        r = AutoTest.UpstreamReason(DwParallelText, DwStack(DwPoolFrames.Concat(new[] { "LivingWorld.Testing.AutoTest.Update()" }).ToArray()));
                        WChk("u16", r == null, $"the start-up pass's failure with a frame of ours in the stack reads '{r}'");
                        break;
                    case 17:
                        r = AutoTest.UpstreamReason(DwKcsgRoadText, "at x");
                        WChk("u17", r == DwRoadReason, $"KCSG's link road overflow reads '{r ?? "ours"}'");
                        r = AutoTest.UpstreamReason(DwEdit("u17", DwKcsgRoadText, "System.OverflowException", "System.NullReferenceException"), "at x");
                        WChk("u17", r == null, $"the same road as a null reference reads '{r}'");
                        r = AutoTest.UpstreamReason(DwEdit("u17", DwKcsgRoadText, "KCSG.SettlementGenUtils.Delaunay..ctor(List`1 doors)", "KCSG.SettlementGenUtils.PathFinder.DoPath(IntVec3 a)"), "at x");
                        WChk("u17", r == null, $"the same road thrown from the path finder reads '{r}'");
                        r = AutoTest.UpstreamReason(DwEdit("u17", DwKcsgRoadText, "kcsg_generateroad", "kcsg_settlement"), "at x");
                        WChk("u17", r == null, $"the same overflow under the settlement symbol reads '{r}'");
                        break;
                    default:
                        r = AutoTest.UpstreamReason(DwKcsgRoadText + "   at LivingWorld.X.Y()\n", "at x");
                        WChk("u18", r == null, $"KCSG's link road with a frame of ours reads '{r}'");
                        r = AutoTest.UpstreamReason(DwKcsgRoadText + "    - PREFIX UrekD.LivingWorld: KCSG.SymbolResolver_Settlement.Resolve <- Void LivingWorld.Patch_KcsgSettlement_Resolve:Prefix(ResolveParams& rp)\n", "at x");
                        WChk("u18", r == null, $"KCSG's link road with a patch line of our KCSG hook reads '{r}'");
                        break;
                }
            }
            finally
            {
                AutoTest.CeHeadless = headless;
            }
            return null;
        }

        // ---- x1 to x5: the conflict notice ----

        /// <summary>Runs the body with the notice's state saved (test conflicts, integrated types, the save's
        /// acknowledgment) and puts it back, with the cached lines dropped.</summary>
        private static void DwWithNotice(Action body)
        {
            List<string> active = IncompatibleMods.TestActive.ToList();
            List<Type> integrated = IncompatibleMods.TestIntegrated.ToList();
            string ack = LivingWorldComponent.Instance?.conflictAck;
            try
            {
                body();
            }
            finally
            {
                IncompatibleMods.TestActive.Clear();
                foreach (string k in active) IncompatibleMods.TestActive.Add(k);
                IncompatibleMods.TestIntegrated.Clear();
                foreach (Type t in integrated) IncompatibleMods.TestIntegrated.Add(t);
                if (LivingWorldComponent.Instance != null) LivingWorldComponent.Instance.conflictAck = ack;
                IncompatibleMods.Invalidate();
            }
        }

        private static void DwRemoveLetter(Letter letter)
        {
            if (letter == null) return;
            if (Find.LetterStack.LettersListForReading.Contains(letter)) Find.LetterStack.RemoveLetter(letter);
            Find.Archive.Remove(letter);
        }

        private static int DwConflictLetters(out int archived)
        {
            string label = "LW_Conflict_LetterLabel".Translate().Resolve();
            archived = Find.Archive.ArchivablesListForReading.Count(a => a is Letter l && l.Label.Resolve() == label);
            return Find.LetterStack.LettersListForReading.Count(l => l.Label.Resolve() == label);
        }

        /// <summary>x1: a conflict (World Domination, made up) is a line and one letter: the second call sends nothing; the letter leaves the stack and the archive afterwards.</summary>
        private static string DwX1()
        {
            Letter letter = null, again = null;
            int stackBefore = DwConflictLetters(out int archiveBefore);
            DwWithNotice(() =>
            {
                try
                {
                    IncompatibleMods.TestActive.Clear();
                    IncompatibleMods.TestActive.Add("wdx");
                    if (LivingWorldComponent.Instance != null) LivingWorldComponent.Instance.conflictAck = null;
                    IncompatibleMods.Invalidate();
                    string line = "LW_Conflict_WorldDomination".Translate().Resolve();
                    WChk("x1", IncompatibleMods.Lines().Contains(line), $"with World Domination made up active the lines are [{string.Join(" | ", IncompatibleMods.Lines())}], expected '{line}' among them");
                    letter = IncompatibleMods.Notify_GameReady();
                    again = IncompatibleMods.Notify_GameReady();
                    WChk("x1", letter != null && letter.Label.Resolve() == "LW_Conflict_LetterLabel".Translate().Resolve(), $"the first call sent '{letter?.Label.Resolve() ?? "nothing"}'");
                    WChk("x1", letter is ChoiceLetter cl && cl.Text.Resolve().IndexOf(line, StringComparison.OrdinalIgnoreCase) >= 0, $"the letter does not carry the conflict's line (the game capitalises each list entry): a {letter?.GetType().Name} with text '{(letter as ChoiceLetter)?.Text.Resolve()}', expected '{line}' in it");
                    WChk("x1", again == null, "the second call sent another letter");
                    WChk("x1", letter != null && Find.LetterStack.LettersListForReading.Contains(letter) && Find.Archive.ArchivablesListForReading.Contains(letter), "the letter is not in the stack and the archive");
                }
                finally
                {
                    DwRemoveLetter(letter);
                    DwRemoveLetter(again);
                }
            });
            int stackAfter = DwConflictLetters(out int archiveAfter);
            WChk("x1", stackAfter == stackBefore && archiveAfter == archiveBefore, $"the conflict letters were {stackBefore} in the stack and {archiveBefore} in the archive, now {stackAfter} and {archiveAfter}");
            return null;
        }

        /// <summary>The foreign worker of the def, with a vanilla worker class of another incident put on it: the case's own setup.</summary>
        private static void DwWithWorker(IncidentDef def, Type workerClass, Action body)
        {
            Type was = def.workerClass;
            try
            {
                def.workerClass = workerClass;
                IncompatibleMods.Invalidate();
                body();
            }
            finally
            {
                def.workerClass = was;
                IncompatibleMods.Invalidate();
            }
        }

        /// <summary>x2: another worker on the trader caravan incident (vanilla's orbital trader worker, whose assembly is Assembly-CSharp) is a foreign worker, and a line that names the incident and the assembly.</summary>
        private static string DwX2()
        {
            IncidentDef def = IncidentDefOf.TraderCaravanArrival;
            Type before = IncompatibleMods.ForeignWorker(def);
            DwWithNotice(() => DwWithWorker(def, typeof(IncidentWorker_OrbitalTraderArrival), () =>
            {
                Type foreign = IncompatibleMods.ForeignWorker(def);
                WChk("x2", foreign == typeof(IncidentWorker_OrbitalTraderArrival), $"the foreign worker of the changed incident reads '{foreign?.Name ?? "none"}'");
                string line = IncompatibleMods.Lines().FirstOrDefault(l => l.Contains(def.defName));
                WChk("x2", line != null && line.Contains("Assembly-CSharp"), $"the lines [{string.Join(" | ", IncompatibleMods.Lines())}] have none naming {def.defName} and Assembly-CSharp");
            }));
            Type after = IncompatibleMods.ForeignWorker(def);
            WChk("x2", after == before, $"after the worker class was put back the foreign worker reads '{after?.Name ?? "none"}', before it was '{before?.Name ?? "none"}'");
            return null;
        }

        /// <summary>x3: the same worker counted as integrated is no conflict and has no line.</summary>
        private static string DwX3()
        {
            IncidentDef def = IncidentDefOf.TraderCaravanArrival;
            DwWithNotice(() =>
            {
                IncompatibleMods.Invalidate();
                bool named = IncompatibleMods.Lines().Any(l => l.Contains(def.defName));
                IncompatibleMods.TestIntegrated.Add(typeof(IncidentWorker_OrbitalTraderArrival));
                DwWithWorker(def, typeof(IncidentWorker_OrbitalTraderArrival), () =>
                {
                    Type foreign = IncompatibleMods.ForeignWorker(def);
                    WChk("x3", foreign == null, $"an integrated worker reads as the foreign worker '{foreign?.Name}'");
                    WChk("x3", named || !IncompatibleMods.Lines().Any(l => l.Contains(def.defName)), $"an integrated worker has a line: [{string.Join(" | ", IncompatibleMods.Lines())}]");
                });
            });
            return null;
        }

        /// <summary>x4 (rw): the real Rim War is a conflict, first in the lines, with one letter in the stack and the archive (the case runs after the reload, so it is the one the save kept).</summary>
        private static string DwX4()
        {
            WChk("x4", IncompatibleMods.TestActive.Count == 0, "fixture: a made-up conflict is set");
            WChk("x4", IncompatibleMods.ActiveKeys().Contains("rimwar"), $"Rim War is active but the conflicts are [{string.Join(", ", IncompatibleMods.ActiveKeys())}]");
            int stack = DwConflictLetters(out int archive);
            WChk("x4", stack == 1 && archive == 1, $"{stack} conflict letters are in the stack and {archive} in the archive, expected one each");
            // One letter after the reload is also what a lost letter that was sent again gives: the kept one was made before the halfway save, a new one only after it.
            int saveTick = AutoTest.StartTick + AutoTest.Days * GenDate.TicksPerDay / 2;
            Letter kept = Find.LetterStack.LettersListForReading.FirstOrDefault(l => l.Label.Resolve() == "LW_Conflict_LetterLabel".Translate().Resolve());
            WChk("x4", kept != null && kept.arrivalTick < saveTick, $"the conflict letter arrived at tick {kept?.arrivalTick}, expected before the halfway save at {saveTick} (a letter sent after the reload is not the one the save kept)");
            List<string> lines = IncompatibleMods.Lines();
            WChk("x4", lines.Count == 1, $"with Rim War the lines are [{string.Join(" | ", lines)}], expected Rim War's alone (no worker line)");
            string first = "LW_Conflict_RimWar".Translate().Resolve();
            WChk("x4", lines.Count > 0 && lines[0] == first, $"the first line reads '{(lines.Count > 0 ? lines[0] : "none")}', expected Rim War's '{first}'");
            return null;
        }

        /// <summary>x5: the real workers are no conflict where Hospitality sets its own (its visitors travel): nothing is foreign.</summary>
        private static string DwX5()
        {
            WChk("x5", IncompatibleMods.TestActive.Count == 0 && IncompatibleMods.TestIntegrated.Count == 0, "fixture: a made-up conflict or integrated worker is set");
            bool hospitality = DwActive("orion.hospitality");
            WChk("x5", HospitalityCompat.Active == hospitality, $"Hospitality is {(hospitality ? "loaded" : "not loaded")} but its integration is {(HospitalityCompat.Active ? "on" : "off")}");
            if (hospitality && HospitalityCompat.Active)
            {
                Type visitors = IncompatibleMods.ForeignWorker(IncidentDefOf.VisitorGroup);
                WChk("x5", visitors == null, $"Hospitality's visitor worker reads as the foreign worker {visitors?.FullName}");
            }
            // The real workers are vanilla's, ours or Hospitality's: no line and no foreign worker, unless a real conflict mod (Rim War, World Domination) is loaded, which has its own line.
            if (!IncompatibleMods.ActiveKeys().Any())
            {
                IncompatibleMods.Invalidate();
                List<string> lines = IncompatibleMods.Lines();
                WChk("x5", lines.Count == 0, $"with no conflict mod the lines are [{string.Join(" | ", lines)}]");
                foreach (IncidentDef def in new[] { IncidentDefOf.RaidEnemy, IncidentDefOf.TraderCaravanArrival, IncidentDefOf.VisitorGroup })
                {
                    Type foreign = IncompatibleMods.ForeignWorker(def);
                    WChk("x5", foreign == null, $"{def.defName} reads the foreign worker {foreign?.FullName}");
                }
            }
            return null;
        }

        // Ask the real pool, before Hospitality randomly thins it. No invitation is pending.
        private static string KnownGuests()
        {
            Map map = Find.AnyPlayerHomeMap;
            Faction faction = Find.FactionManager.AllFactionsListForReading.First(f => FactionState.IsSimulated(f)
                && !f.HostileTo(Faction.OfPlayer) && f.def.humanlikeFaction && !f.IsPlayer);
            var parms = new IncidentParms { target = map, faction = faction };
            MethodInfo pool = AccessTools.Method("Hospitality.Utilities.SpawnGroupUtility:GetKnownPawns");
            Pawn pawn = TestPeople.New(faction.def.basicMemberKind ?? faction.RandomPawnKind(), faction, 30f);
            bool Listed() => ((IEnumerable<Pawn>)pool.Invoke(null, new object[] { parms })).Contains(pawn);
            LivingWorldComponent world = LivingWorldComponent.Instance;
            var ward = new WardRecord { pawn = pawn, state = WardState.Coming };
            var trip = new HomewardTrip { pawn = pawn, launched = SimClock.Now };
            Caravan caravan = null;
            Find.WorldPawns.PassToWorld(pawn, PawnDiscardDecideMode.KeepForever);
            try
            {
                WChk("guests", Invitations.Current == null && Listed(), "a free adult was not a candidate");
                (world.lw_ward ??= new()).Add(ward);
                WChk("guests", !Listed(), "a guest heir was available");
                world.lw_ward.Remove(ward);
                (world.lw_homeward ??= new()).Add(trip);
                WChk("guests", !Listed(), "someone on the way home was available");
                world.lw_homeward.Remove(trip);
                Faction.OfPlayer.kidnapped.KidnappedPawnsListForReading.Add(pawn);
                WChk("guests", !Listed(), "an abductee was available");
                Faction.OfPlayer.kidnapped.KidnappedPawnsListForReading.Remove(pawn);
                WChk("guests", Listed(), "release did not restore eligibility");
                caravan = CaravanMaker.MakeCaravan(new[] { pawn }, faction, map.Tile, true);
                WChk("guests", !pawn.IsPrisoner && !Listed() && caravan.ContainsPawn(pawn), "a free caravan member was available");
                caravan.RemovePawn(pawn);
                caravan.Destroy();
                caravan = null;
                WChk("guests", Listed(), "a former traveller was still excluded");
                pawn.guest.SetGuestStatus(Faction.OfPlayer, GuestStatus.Prisoner);
                Prisoners.Notify_Captured(pawn, (faction, -1, "Test town"));
                caravan = CaravanMaker.MakeCaravan(new[] { pawn }, Faction.OfPlayer, map.Tile, true);
                PrisonerRecord record = Prisoners.RecordOf(pawn);
                WChk("guests", record != null && pawn.IsPrisonerOfColony && Find.WorldPawns.Contains(pawn) && !Listed()
                    && caravan.ContainsPawn(pawn) && record == Prisoners.RecordOf(pawn), "a caravan prisoner entered the guest pool or lost custody");
            }
            finally
            {
                world.lw_ward?.Remove(ward);
                world.lw_homeward?.Remove(trip);
                Faction.OfPlayer.kidnapped.KidnappedPawnsListForReading.Remove(pawn);
                caravan?.RemovePawn(pawn);
                if (caravan?.Spawned == true) caravan.Destroy();
                world.prisoners.RemoveAll(r => r.pawn == pawn);
                Find.WorldPawns.RemoveAndDiscardPawnViaGC(pawn);
            }
            return null;
        }

        // ---- o1, o2: Trader Ships ----

        /// <summary>o1: a ship from orbit has no origin town (it is none of the traders the market reads).</summary>
        private static string DwO1()
        {
            TraderKindDef kind = DefDatabase<TraderKindDef>.AllDefsListForReading.FirstOrDefault(d => d.orbital);
            WChk("o1", kind != null, "fixture: no orbital trader kind");
            if (kind == null) return null;
            Rand.PushState(0x4F524231);
            try
            {
                CompSettlementLife origin = MarketTrade.OriginOf(new TradeShip(kind, null));
                WChk("o1", origin == null, $"an orbital trade ship has the origin {origin?.Settlement?.Label}");
            }
            finally
            {
                Rand.PopState();
            }
            return null;
        }

        /// <summary>o2 (ts): a landed ship of Trader Ships is a trade ship too, and has no origin town.</summary>
        private static string DwO2()
        {
            Type ship = AccessTools.TypeByName("TraderShips.LandedShip");
            WChk("o2", ship != null && typeof(ITrader).IsAssignableFrom(ship), "Trader Ships is active but TraderShips.LandedShip is not a trader");
            if (ship == null || !typeof(ITrader).IsAssignableFrom(ship)) return null;
            var landed = (ITrader)System.Runtime.CompilerServices.RuntimeHelpers.GetUninitializedObject(ship);
            CompSettlementLife origin = MarketTrade.OriginOf(landed);
            WChk("o2", origin == null, $"a landed ship has the origin {origin?.Settlement?.Label}");
            return null;
        }

        // ---- d1, d2: DPA's Analyzer.xml ----

        /// <summary>The root file's entries as DPA reads them: node name, then each method line (DPA reads the file in the mod's root folder, one type per child of the root).</summary>
        private static List<(string node, string line)> DwAnalyzerLines(string c, out int nodes)
        {
            nodes = 0;
            var lines = new List<(string, string)>();
            string path = Path.Combine(LoadedModManager.GetMod<LivingWorldMod>().Content.RootDir, "Analyzer.xml");
            WChk(c, File.Exists(path), $"{path} does not exist");
            if (!File.Exists(path)) return lines;
            var doc = new XmlDocument();
            doc.Load(path);
            var typeNames = new HashSet<string>();
            foreach (XmlNode node in doc.DocumentElement.ChildNodes)
            {
                nodes++;
                WChk(c, node.NodeType == XmlNodeType.Element, $"the root of Analyzer.xml holds a {node.NodeType} node (DPA makes a type of every child)");
                if (node.NodeType != XmlNodeType.Element) continue;
                WChk(c, node.Name.StartsWith("LivingWorld_", StringComparison.Ordinal), $"the entry '{node.Name}' is not named LivingWorld_*");
                // DPA keeps a type's letters only: two entries that read alike throw at its start-up.
                WChk(c, typeNames.Add(new string(node.Name.Where(char.IsLetter).ToArray())), $"the entry '{node.Name}' has the same letters as another");
                foreach (XmlNode kind in node.ChildNodes)
                {
                    WChk(c, kind.Name.ToLowerInvariant() == "methods", $"'{node.Name}' holds a '{kind.Name}' (only methods are used)");
                    foreach (XmlNode li in kind.ChildNodes) lines.Add((node.Name, li.InnerText));
                }
            }
            return lines;
        }

        /// <summary>DPA's Utility.MethodsNamed, as its 1.7.21 build reads a line: the type and the method name after the last colon; the declared methods of the first type up the chain that has one.</summary>
        private static IEnumerable<MethodInfo> DwMethodsNamed(string typeColonName)
        {
            int colon = typeColonName.LastIndexOf(':');
            if (colon <= 0) yield break;
            string name = typeColonName.Substring(colon + 1).Trim();
            Type type = AccessTools.TypeByName(typeColonName.Substring(0, colon).Trim());
            while (type != null)
            {
                List<MethodInfo> list = AccessTools.GetDeclaredMethods(type).Where(m => m.Name == name).ToList();
                if (list.Count != 0)
                {
                    foreach (MethodInfo m in list.Count != 1 ? list.Where(m => !m.IsAbstract && !m.IsGenericMethod && !m.ContainsGenericParameters).ToList() : list) yield return m;
                    break;
                }
                type = type.BaseType;
            }
        }

        /// <summary>d1: Analyzer.xml is in the mod's root, names at least four entries, and every line names a method that DPA's rule finds.</summary>
        private static string DwD1()
        {
            List<(string node, string line)> lines = DwAnalyzerLines("d1", out int nodes);
            WChk("d1", nodes >= 4, $"Analyzer.xml has {nodes} entries, expected at least 4");
            WChk("d1", lines.Count >= nodes, $"Analyzer.xml has {lines.Count} method lines");
            foreach ((string node, string line) in lines)
                WChk("d1", DwMethodsNamed(line).Any(), $"{node}: '{line}' names no method");
            return null;
        }

        /// <summary>d2 (perf): DPA's own Utility.MethodsNamed finds a method for every line.</summary>
        private static string DwD2()
        {
            MethodInfo find = AccessTools.Method("Analyzer.Profiling.Utility:MethodsNamed", new[] { typeof(string) });
            WChk("d2", find != null, "DPA is active but Analyzer.Profiling.Utility.MethodsNamed(string) is missing: its API changed");
            if (find == null) return null;
            foreach ((string node, string line) in DwAnalyzerLines("d2", out _))
            {
                int found = ((IEnumerable<MethodInfo>)find.Invoke(null, new object[] { line })).Count();
                WChk("d2", found > 0, $"{node}: DPA finds no method for '{line}'");
            }
            return null;
        }

        // ---- r1, r2: RimHUD's value ----

        /// <summary>r1: a visitor from a town (made up, as a merchant of the town is) gives RimHUD the first line of the inspect pane as the value and the whole of it as the tooltip; a colonist gives nothing.</summary>
        private static string DwR1()
        {
            Map map = Find.AnyPlayerHomeMap;
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            CompSettlementLife town = map == null || comp == null ? null : comp.activeSettlements.FirstOrDefault(s => s.Settlement.Faction != null && !s.Settlement.Faction.IsPlayer && !s.Settlement.Faction.defeated
                && FactionState.IsSimulated(s.Settlement.Faction) && Figures.FindFor(s.Settlement.ID, FigureRole.Merchant) == null);
            if (town == null) return DwNoVisitor;
            Faction faction = town.Settlement.Faction;
            Pawn pawn = PawnGenerator.GeneratePawn(new PawnGenerationRequest(faction.RandomPawnKind(), faction, PawnGenerationContext.NonPlayer, forceGenerateNewPawn: true, canGeneratePawnRelations: false));
            Find.WorldPawns.PassToWorld(pawn);
            Figure figure = pawn.Faction == faction && pawn.RaceProps.Humanlike ? Figures.Register(pawn, FigureRole.Merchant, town.Settlement) : null;
            try
            {
                if (figure == null) return DwNoVisitor;
                Find.WorldPawns.RemovePawn(pawn);
                GenSpawn.Spawn(pawn, CellFinder.RandomClosewalkCellNear(map.Center, map, 8), map);
                string all = PawnInspect.ExtraLines(pawn);
                WChk("r1", !all.NullOrEmpty(), $"fixture: the inspect pane of the made-up visitor of {town.Settlement.Label} is empty");
                if (all.NullOrEmpty()) return null;
                (_, string value, Func<string> tooltip, _, _) = RimHudCompat.GetParameters(pawn);
                string first = all.Split('\n')[0].Trim();
                WChk("r1", value == first, $"the value reads '{value}', expected the first line of the pane '{first}'");
                WChk("r1", tooltip != null && tooltip() == all, $"the tooltip reads '{tooltip?.Invoke()}', expected the whole pane");
                Pawn colonist = map.mapPawns.FreeColonists.FirstOrDefault();
                WChk("r1", colonist != null, "fixture: no colonist on the home map");
                if (colonist != null)
                {
                    (string cl, string cv, Func<string> ct, _, _) = RimHudCompat.GetParameters(colonist);
                    WChk("r1", cl == null && cv == null && ct == null, $"a colonist gives the label '{cl}', value '{cv}' and a tooltip {(ct == null ? "of none" : "of something")}");
                }
            }
            finally
            {
                if (pawn.Spawned) pawn.DeSpawn();
                if (figure != null) comp.figures.Remove(figure);
                Figures.ResetCache();
                if (!pawn.Discarded)
                {
                    if (!Find.WorldPawns.Contains(pawn)) Find.WorldPawns.PassToWorld(pawn);
                    Find.WorldPawns.RemoveAndDiscardPawnViaGC(pawn);
                }
            }
            return null;
        }

        /// <summary>r2 (perf): RimHUD has accepted the widget: LW_PawnStory is a CustomValueDef that points at our class and was initialized (a def RimHUD cannot bind logs an error at start-up and stays out of its layout editor).</summary>
        private static string DwR2()
        {
            Type type = AccessTools.TypeByName("RimHUD.CustomValueDef");
            WChk("r2", type != null, "RimHUD is active but RimHUD.CustomValueDef is missing");
            if (type == null) return null;
            Def def = GenDefDatabase.GetDef(type, "LW_PawnStory", errorOnFail: false);
            WChk("r2", def != null, "no RimHUD.CustomValueDef named LW_PawnStory is loaded");
            if (def == null) return null;
            object initialized = AccessTools.Property(type, "Initialized")?.GetValue(def);
            WChk("r2", initialized is bool b && b, $"LW_PawnStory is not initialized (Initialized reads {initialized ?? "missing"})");
            WChk("r2", AccessTools.Field(type, "defClass")?.GetValue(def) as Type == typeof(RimHudCompat), "LW_PawnStory's defClass is not LivingWorld.RimHudCompat");
            MethodInfo get = AccessTools.Method(typeof(RimHudCompat), nameof(RimHudCompat.GetParameters), new[] { typeof(Pawn) });
            WChk("r2", get != null && get.ReturnType == typeof((string, string, Func<string>, Action, Action)), "RimHudCompat.GetParameters does not return the tuple RimHUD binds by");
            return null;
        }
    }
}
