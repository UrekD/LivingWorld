using System;
using System.Collections.Generic;
using System.Reflection;
using System.Text;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace LivingWorld.Testing
{
    /// <summary>
    /// Equivalence of the two history paths: the synchronous WorldHistory.Generate (the pre-chunked behaviour) and the
    /// chunked GenerateChunked must produce the SAME history for the same seed - the check hashes every chronicle entry
    /// (id, tick, defName, text, causes, factions, actors, tile, place, figures) into one digest and logs
    /// [LivingWorld:chunk] phase=&lt;phase&gt; path=&lt;path&gt; digest=&lt;hex&gt;. Run the same seed/years through both
    /// phases (tools/history-chunk-equivalence.sh, LW_CHUNK_PHASE=sync vs the default chunked) and compare the digests;
    /// with LIVINGWORLD_DETERMINISM=1 the per-day [LivingWorld:det] lines must match line for line too.
    /// The phase comes from LW_CHUNK_PHASE (default: chunked) and is the ONLY difference between the two runs.
    /// The same line carries state=&lt;hex&gt;, a digest of the world the history leaves (towns, factions and their rulers, wars, goodwill, roads,
    /// legends), and ids=&lt;n&gt;, the thing ids the history used. Plan "history-twice" generates one seed twice in one process, the second time with other
    /// thing ids and other people before the history (<see cref="BeforeHistory"/>), and compares the digests; then it asks each hook of <see cref="HistoryPeople"/> directly
    /// (<see cref="ProbeHooks"/>), since a history may be the same by luck with one of them gone. Plan "history-prelanding" compares two histories in the same way that ran on the
    /// site page, with Back and the same seed again between them (<see cref="RegeneratedProblem"/>), and looks at the starting colonists (<see cref="CheckColonists"/>). tools/history-golden.sh determinism compares the digests between two processes.
    /// </summary>
    internal static class HistoryChunkChecks
    {
        private static string digest;
        // The finished histories of this process, in order.
        private static readonly List<Finished> finished = new List<Finished>();
        // What the plan found wrong while its histories ran and right after them; CheckTwice and RegeneratedProblem report it at the end.
        private static readonly List<string> problems = new List<string>();
        // The people put in the way of the second history: one more person of each ruler's kind and faction, and one more child of each ruler, on the map.
        private static readonly List<Pawn> strangers = new List<Pawn>(), relatives = new List<Pawn>();
        private static string startLeaders;
        private static PlanetTile currentTile;
        private static float currentTemperature;
        private static int currentScars;
        private static bool currentTileLegal, currentFaithPresent;

        /// <summary>A finished history: its digests, the thing id counter its world and it found, its first id and the ids used, the leaders it started with, the rulers it made and the hooks that stayed away.</summary>
        private sealed class Finished
        {
            internal ulong chronicle, state;
            internal int worldIdBefore, idBefore, firstId, idsUsed, rulers;
            internal string startLeaders, silentHooks;
            internal PlanetTile tile;
            internal float temperature;
            internal int scars;
            internal bool tileLegal, faithPresent;
        }

        /// <summary>True when this run takes the synchronous path (LW_CHUNK_PHASE=sync); StartHistory honours it.</summary>
        internal static bool ForceSync => System.Environment.GetEnvironmentVariable("LW_CHUNK_PHASE") == "sync";

        internal static void Register()
        {
            AutoTest.Checks.Add(Check);
            if (AutoTest.Plan == "history-twice") AutoTest.Checks.Add(CheckTwice);
        }

        private static IEnumerable<string> CheckTwice()
        {
            if (finished.Count != 2)
            {
                yield return $"history-twice finished {finished.Count} histories, not 2";
                yield break;
            }
            Finished a = finished[0], b = finished[1];
            LWLog.Message($"[LivingWorld:test] history-twice preconditions: tile1={a.tile} temperature1={a.temperature:F2} scars1={a.scars}; tile2={b.tile} temperature2={b.temperature:F2} scars2={b.scars}");
            if (!a.tile.Valid || !b.tile.Valid || !a.tileLegal || !b.tileLegal)
                yield return "history-twice: both starting tiles must be legal landing tiles";
            if (AutoTest.OtherSite && (a.tile == b.tile || float.IsNaN(a.temperature) || float.IsNaN(b.temperature) || System.Math.Abs(a.temperature - b.temperature) < 15.0))
                yield return $"history-twice: expected different climates at least 15 degrees apart, got {a.tile} ({a.temperature:F2}) and {b.tile} ({b.temperature:F2})";
            if (ModsConfig.IdeologyActive)
            {
                if (!a.faithPresent || !b.faithPresent)
                    yield return "history-twice: both worlds need a player's primary faith to compare scar requirements";
                if ((a.scars > 0) == (b.scars > 0))
                    yield return $"history-twice: expected exactly one primary faith to demand scars, got {a.scars} and {b.scars}";
            }
            else if (a.scars != 0 || b.scars != 0)
                yield return $"history-twice: without Ideology only the tile may differ, got scar values {a.scars} and {b.scars}";
            foreach (string p in Compare(a, b)) yield return p;
            if (a.idBefore == b.idBefore) yield return $"history-twice: both histories found the thing id counter at {a.idBefore}, so the run shows nothing about what is made before a history";
            foreach (Finished f in finished)
                if (f.rulers == 0) yield return "history-twice: a history made no ruler, so it shows nothing about the people of history (is LIVINGWORLD_HISTORY_YEARS too short?)";
            foreach (string p in problems) yield return p;
        }

        /// <summary>Plan history-prelanding: what differs between the first world's history and the one of the same seed generated again after Back, or null.</summary>
        internal static string RegeneratedProblem()
        {
            if (finished.Count != 2) return $"the chain finished {finished.Count} histories, not 2";
            var all = new List<string>(Compare(finished[0], finished[1]));
            all.AddRange(problems);
            return all.Count == 0 ? null : string.Join("; ", all);
        }

        /// <summary>What two histories of one seed must have in common.</summary>
        private static IEnumerable<string> Compare(Finished a, Finished b)
        {
            if (a.worldIdBefore == b.worldIdBefore) yield return $"both worlds found the thing id counter at {a.worldIdBefore}, so the run shows nothing about the ids a world starts at";
            if (a.startLeaders != b.startLeaders) yield return $"the same seed gave the first leaders other thing ids (WorldGenerator.GenerateWorld hook): {a.startLeaders} and {b.startLeaders}";
            if (a.firstId != b.firstId) yield return $"the two histories started at the thing ids {a.firstId} and {b.firstId}, not at the same round one";
            if (a.idsUsed != b.idsUsed) yield return $"the two histories used {a.idsUsed} and {b.idsUsed} thing ids";
            if (a.chronicle != b.chronicle) yield return $"the same seed gave two chronicles in one process: {a.chronicle:x16} and {b.chronicle:x16}";
            if (a.state != b.state) yield return $"the same seed gave two worlds in one process: {a.state:x16} and {b.state:x16}";
            if (a.silentHooks != null) yield return "a hook of history's people stayed away: " + a.silentHooks;
            if (b.silentHooks != null) yield return "a hook of history's people stayed away: " + b.silentHooks;
        }

        private static IEnumerable<string> Check()
        {
            // A process that never generated a history (a loaded save with historyDone scribed, the unsafe-skip path,
            // which sets LastYearsUsed to 0) has nothing to digest: only a started-and-not-finished history is a problem.
            if (digest == null && WorldHistory.LastYearsUsed > 0) yield return "history never finished (no [LivingWorld:chunk] digest logged)";
            var comp = LivingWorldComponent.Instance;
            if (comp != null && !comp.historyDone) yield return "historyDone not set after generation";
            if (WorldHistory.Running) yield return "history still running at end of run";
        }

        internal static void CaptureStart(bool legal)
        {
            if (!Twice) return;
            currentTile = Find.GameInitData == null ? PlanetTile.Invalid : Find.GameInitData.startingTile;
            currentTemperature = currentTile.Valid ? Find.WorldGrid[currentTile].temperature : float.NaN;
            Ideo faith = Faction.OfPlayer?.ideos?.PrimaryIdeo;
            currentFaithPresent = faith != null;
            currentScars = 0;
            if (faith != null)
                foreach (Precept p in faith.PreceptsListForReading)
                    if (p?.def != null && p.def.requiredScars > currentScars)
                        currentScars = p.def.requiredScars;
            currentTileLegal = legal;
        }

        /// <summary>Called from WorldHistory.Tail once the chronicle is final. Records and logs under autotest, and on plain
        /// runs too when LIVINGWORLD_CHUNK_DIGEST=1 (the equivalence script compares the digests; a normal run can opt in).</summary>
        internal static void OnHistoryDone(LivingWorldComponent comp)
        {
            if (!Testing.AutoTest.Active && System.Environment.GetEnvironmentVariable("LIVINGWORLD_CHUNK_DIGEST") != "1") return;
            string path = WorldHistory.LastWasChunked ? "chunked" : "sync";
            string phase = ForceSync ? "sync" : "chunked";
            ulong h = ChronicleDigest(comp);
            digest = h.ToString("x16");
            int entries = comp.chronicle?.Count ?? 0;
            ulong state = StateDigest(comp);
            finished.Add(new Finished
            {
                chronicle = h, state = state, worldIdBefore = HistoryPeople.WorldIdBefore, idBefore = HistoryPeople.IdBefore, firstId = HistoryPeople.FirstId, idsUsed = HistoryPeople.IdsUsed,
                rulers = HistoryPeople.RulersMade, startLeaders = startLeaders, silentHooks = HistoryPeople.SilentHooks(),
                tile = currentTile, temperature = currentTemperature, scars = currentScars, tileLegal = currentTileLegal, faithPresent = currentFaithPresent,
            });
            LWLog.Message($"[LivingWorld:chunk] phase={phase} path={path} digest={digest} entries={entries} state={state:x16} ids={HistoryPeople.IdsUsed} rulers={HistoryPeople.RulersMade} hooks={HistoryPeople.HookCalls} before={HistoryPeople.IdBefore}");
            if (DeterminismLog.Probe && comp?.chronicle != null)
            {
                foreach (ChronicleEntry e in comp.chronicle.entries)
                {
                    LWLog.Message($"[LivingWorld:chro] phase={phase} id={e.id} ta={e.ticksAbs} def={e.defName} cA={e.factionA} cB={e.factionB} wo={e.worldObjectId} tile={e.tile} pl={e.involvesPlayer} place={e.placeName} cause={e.causeId} txt={e.text}");
                }
            }
            if (Twice || PreLanding) AfterHistory();
        }

        private static bool Twice => AutoTest.Active && AutoTest.Plan == "history-twice";
        private static bool PreLanding => AutoTest.Active && AutoTest.Plan == "history-prelanding";

        /// <summary>
        /// Before a history starts: notes the ids of the leaders the world came with. Plan history-twice then makes, before the second history, the people another process's map might
        /// have made: a stranger of each ruler's kind and faction waits to be taken for an heir; a child of each ruler stands on the map, which in play spares the ruler.
        /// Plan history-prelanding makes starting colonists there when the game has none yet. Never throws: an exception here would abort the history.
        /// </summary>
        internal static void BeforeHistory(LivingWorldComponent comp)
        {
            if (!(Twice || PreLanding) || comp == null) return;
            Rand.PushState(20261225);
            try
            {
                var ids = new StringBuilder();
                foreach (Faction f in Find.FactionManager.AllFactionsListForReading)
                    if (f.leader != null) ids.Append(f.loadID).Append(':').Append(f.leader.thingIDNumber).Append(' ');
                startLeaders = ids.ToString();
                if (finished.Count == 0) return;
                if (PreLanding) MeetTheColonists();
                else if (finished.Count == 1) MeetTheRulers();
            }
            catch (System.Exception e)
            {
                problems.Add("before a history: " + e);
            }
            finally
            {
                Rand.PopState();
            }
        }

        private static void MeetTheRulers()
        {
            Map map = Find.AnyPlayerHomeMap;
            foreach (Faction f in Find.FactionManager.AllFactionsListForReading.ListFullCopy())
            {
                if (f.defeated || !FactionState.IsSimulated(f) || !Rulers.Mortal(f.leader, history: true) || !f.leader.RaceProps.Humanlike) continue;
                Pawn stranger = PawnGenerator.GeneratePawn(Request(f.leader.kindDef, f, forceNew: true));
                Find.WorldPawns.PassToWorld(stranger, PawnDiscardDecideMode.KeepForever);
                strangers.Add(stranger);
                if (map == null) continue;
                Pawn child = PawnGenerator.GeneratePawn(Request(PawnKindDefOf.Colonist, null, forceNew: true));
                child.relations.AddDirectRelation(PawnRelationDefOf.Parent, f.leader);
                GenSpawn.Spawn(child, CellFinder.RandomClosewalkCellNear(map.Center, map, 8), map);
                HealthUtility.TryAnesthetize(child); // stays where it is should a frame tick
                relatives.Add(child);
            }
            if (strangers.Count == 0 || relatives.Count == 0)
                problems.Add($"history-twice put {strangers.Count} strangers and {relatives.Count} relatives of rulers in the second history's way, so the run shows little about who is there before it");
        }

        /// <summary>
        /// Without Ideology the game makes the starting colonists with the world, before every history on the site page. With it they come after, so the first history had none:
        /// the later ones get some, by the game's own way. Their kin are taken from them, since a ruler who is kin to a colonist is spared in history too (<see cref="Rulers.Mortal(Pawn, bool)"/>).
        /// </summary>
        private static void MeetTheColonists()
        {
            List<Pawn> colonists = Find.GameInitData.startingAndOptionalPawns;
            if (colonists.Count > 0) return;
            Find.Scenario.PostIdeoChosen();
            foreach (Pawn p in colonists) p.relations.ClearAllRelations();
        }

        private static PawnGenerationRequest Request(PawnKindDef kind, Faction faction, bool forceNew, System.Predicate<Pawn> only = null) =>
            new PawnGenerationRequest(kind, faction, forceGenerateNewPawn: forceNew, canGeneratePawnRelations: false, validatorPreGear: only,
                minChanceToRedressWorldPawn: forceNew ? null : 1f, forbidAnyTitle: true);

        /// <summary>Right after a history (the end of the run is too late: the save and reload, or the landing, changes the lists). The findings go to <see cref="problems"/>.</summary>
        private static void AfterHistory()
        {
            Rand.PushState(20261226);
            try
            {
                CheckKin();
                if (PreLanding) CheckColonists();
                else if (finished.Count == 2) ProbeHooks();
            }
            catch (System.Exception e)
            {
                problems.Add("after a history: " + e);
            }
            finally
            {
                Rand.PopState();
            }
        }

        /// <summary>Nobody made in history is related to somebody from before it.</summary>
        private static void CheckKin()
        {
            foreach (Pawn p in PawnsFinder.AllMapsWorldAndTemporary_AliveOrDead.ListFullCopy())
            {
                if (p.thingIDNumber < HistoryPeople.FirstId || p.relations == null) continue;
                foreach (DirectPawnRelation r in p.relations.DirectRelations)
                    if (r.otherPawn != null && r.otherPawn.thingIDNumber < HistoryPeople.FirstId)
                        problems.Add($"{p.LabelShort} of history {finished.Count} is kin ({r.def.defName}) to {r.otherPawn.LabelShort}, who was there before it");
            }
        }

        /// <summary>A history on the site page that had starting colonists before it (without Ideology each one, with it the second): they bear ids from before it, stand in the game's
        /// list of every pawn, and nobody of history is generated among them.</summary>
        private static void CheckColonists()
        {
            if (ModsConfig.IdeologyActive && finished.Count < 2) return;
            List<Pawn> colonists = Find.GameInitData.startingAndOptionalPawns;
            if (colonists.Count == 0)
            {
                problems.Add($"history {finished.Count} on the site page had no starting colonists before it, so the run shows nothing about them");
                return;
            }
            foreach (Pawn p in colonists)
                if (p.thingIDNumber >= HistoryPeople.FirstId) problems.Add($"the starting colonist {p.LabelShort} has the id {p.thingIDNumber}, among the people of history (from {HistoryPeople.FirstId})");
            if (!PawnsFinder.AllMapsWorldAndTemporary_AliveOrDead.Exists(colonists.Contains)) problems.Add("the starting colonists are not in the list of every pawn, so the run shows nothing about them");
            if (SeenInHistory().Exists(colonists.Contains)) problems.Add("a person of history is generated among the starting colonists (PawnsFinder.AllMapsWorldAndTemporary_AliveOrDead hook)");
        }

        /// <summary>The list of every pawn as the generation of a person of history reads it.</summary>
        private static List<Pawn> SeenInHistory()
        {
            HistoryPeople.Generating++;
            try
            {
                return PawnsFinder.AllMapsWorldAndTemporary_AliveOrDead.ListFullCopy();
            }
            finally
            {
                HistoryPeople.Generating--;
            }
        }

        /// <summary>
        /// Asks each hook of <see cref="HistoryPeople"/> for what it is there to do, and once without it: a probe that finds nothing to do without the hook proves nothing with it,
        /// which is a problem too. Leaves nobody behind. <see cref="ProbeRedress"/> covers world pawns taken again;
        /// <see cref="CheckKin"/> and <see cref="ProbePeople"/> cover kin and names in use;
        /// <see cref="ProbeNames"/> covers solid-name order.
        /// </summary>
        private static void ProbeHooks()
        {
            var made = new List<Pawn>();
            try
            {
                ProbeGuard();
                ProbeRedress(made);
                ProbePeople(made);
                ProbeNames();
                ProbeIds();
                ProbeWarmth();
                ProbeFaithScope();
                ProbeScars();
                ProbePlayerHolds();
            }
            finally
            {
                foreach (Pawn p in made) Remove(p);
                foreach (Pawn p in strangers) Remove(p);
                foreach (Pawn p in relatives) Remove(p);
                strangers.Clear();
                relatives.Clear();
            }
        }

        /// <summary>A same-seed hook that went missing is back before the next person of history is made. The repairs made here are not counted as the run's own.</summary>
        private static void ProbeGuard()
        {
            Log.Message("[LivingWorld:test] history-twice: the SILENT HOOK lines below are made by the test");
            var harmony = new HarmonyLib.Harmony(LivingWorldStartup.HarmonyId);
            foreach ((HookGuard.Hook hook, _) in HookGuard.Past)
            {
                int all = HookGuard.Repairs, own = hook.repairs;
                hook.repairs = 0;
                HookGuard.AskPast();
                if (hook.Is(typeof(Patch_PawnApparelGenerator_HistoryPeople)) || hook.Is(typeof(Patch_JobDriver_Scarify_HistoryPeople)))
                {
                    MethodInfo earlier = HarmonyLib.AccessTools.Method(typeof(HistoryChunkChecks), nameof(ThrowBeforeAnswer));
                    try
                    {
                        harmony.Patch(hook.Target, prefix: new HarmonyLib.HarmonyMethod(earlier) { priority = HarmonyLib.Priority.First });
                        hook.lastError = null;
                        HookGuard.AskPast();
                        if (hook.lastError?.Message != "history probe with pawn" || hook.failures != 1 || !HookOn(hook))
                            problems.Add($"history-twice: {hook.Name} had no pawn or treated an earlier error as a silent hook");
                    }
                    finally
                    {
                        harmony.Unpatch(hook.Target, earlier);
                    }
                    HookGuard.AskPast();
                    if (hook.failures != 0) problems.Add($"history-twice: {hook.Name} did not answer after an earlier error");
                }
                if (HookGuard.Repairs != all) problems.Add($"history-twice: the working hook {hook.Name} was re-applied");
                hook.TakeOff(harmony);
                HookGuard.AskPast();
                bool mended = HookGuard.Repairs == all + 1 && hook.repairs == 1;
                HookGuard.AskPast();
                if (!mended || HookGuard.Repairs != all + 1) problems.Add($"history-twice: the missing hook {hook.Name} gave {HookGuard.Repairs - all} repairs and must give one that holds (on it: {string.Join(", ", HarmonyLib.Harmony.GetPatchInfo(hook.Target)?.Owners ?? (IEnumerable<string>)System.Array.Empty<string>())}; last error {hook.lastError?.GetType().Name ?? "none"})");
                if (!mended) hook.PutOn(harmony);
                (HookGuard.Repairs, hook.repairs) = (all, own);
            }
        }

        private static void ThrowBeforeAnswer(Pawn pawn) =>
            throw new InvalidOperationException(pawn == null ? "history probe without pawn" : "history probe with pawn");

        /// <summary>A request that would rather take the waiting stranger makes a new person in history, and takes the stranger outside it.</summary>
        private static void ProbeRedress(List<Pawn> made)
        {
            int taken = 0;
            foreach (Pawn stranger in strangers)
            {
                Faction f = stranger.Faction;
                if (f == null || f.defeated || stranger.Dead || !Find.WorldPawns.Contains(stranger)) continue;
                int next = HistoryPeople.FirstId + HistoryPeople.IdsUsed;
                bool Only(Pawn p) => p == stranger || p.thingIDNumber >= next; // nobody else of the world may be taken for this
                Pawn heir;
                HistoryPeople.InDay = true;
                try
                {
                    heir = PawnGenerator.GeneratePawn(Request(stranger.kindDef, f, forceNew: false, Only));
                }
                finally
                {
                    HistoryPeople.InDay = false;
                }
                if (heir == stranger)
                {
                    problems.Add($"history took {stranger.LabelShort} of {f.Name}, who was there before it, for a new person (PawnGenerator.GeneratePawn hook)");
                    continue;
                }
                made.Add(heir);
                Pawn other = PawnGenerator.GeneratePawn(Request(stranger.kindDef, f, forceNew: false, Only));
                if (other == stranger) taken++;
                else made.Add(other);
            }
            if (taken == 0) problems.Add("history-twice: no stranger was taken again outside history either, so the redress probe shows nothing");
        }

        /// <summary>The list of every pawn holds only history's people while one of them is generated, in the order of their ids.</summary>
        private static void ProbePeople(List<Pawn> made)
        {
            int first = made.Count;
            for (int i = 0; i < 3; i++) made.Add(PawnGenerator.GeneratePawn(Request(PawnKindDefOf.Colonist, null, forceNew: true)));
            for (int i = made.Count - 1; i >= first; i--) Find.WorldPawns.PassToWorld(made[i], PawnDiscardDecideMode.KeepForever); // the last made comes first
            List<Pawn> shared = PawnsFinder.AllMapsWorldAndTemporary_AliveOrDead;
            List<Pawn> raw = shared.ListFullCopy(), seen = SeenInHistory();
            if (!System.Linq.Enumerable.SequenceEqual(shared, raw)) problems.Add("history-twice: generating a pawn changed the shared pawn list");
            if (seen.Exists(p => p.thingIDNumber < HistoryPeople.FirstId)) problems.Add("a person of history is generated among people from before it (PawnsFinder.AllMapsWorldAndTemporary_AliveOrDead hook)");
            if (!Ascending(seen)) problems.Add("a person of history is generated among people in no fixed order (PawnsFinder.AllMapsWorldAndTemporary_AliveOrDead hook)");
            if (raw.RemoveAll(p => p.thingIDNumber < HistoryPeople.FirstId) == 0) problems.Add("history-twice: nobody was there before history, so the probe of the list of every pawn shows nothing");
            if (Ascending(raw)) problems.Add("history-twice: the list of every pawn is in the order of the ids by itself, so the probe of its order shows nothing");
        }

        private static bool Ascending(List<Pawn> pawns)
        {
            for (int i = 1; i < pawns.Count; i++)
                if (pawns[i - 1].thingIDNumber > pawns[i].thingIDNumber) return false;
            return true;
        }

        /// <summary>One seed picks one solid name with the hook; first build a no-hook control that picks different names.</summary>
        private static void ProbeNames()
        {
            const int firstShuffle = 1, secondShuffle = 2;
            int pickSeed = 0;
            bool control = false;
            World beforeControl = Current.CreatingWorld;
            Current.CreatingWorld = null;
            try
            {
                for (int seed = 20261227; seed < 20261227 + 64; seed++)
                {
                    NameTriple a = PickName(firstShuffle, seed), b = PickName(secondShuffle, seed);
                    if (a == null || b == null || a.Equals(b)) continue;
                    pickSeed = seed;
                    control = true;
                    break;
                }
            }
            finally
            {
                Current.CreatingWorld = beforeControl;
            }
            if (!control)
            {
                Log.Message("[LivingWorld:test] history-twice: the game picked the same solid names whatever the order of its lists: the name probe has nothing to show");
                return;
            }
            NameTriple x, y;
            HistoryPeople.Generating++;
            try
            {
                x = PickName(firstShuffle, pickSeed);
                y = PickName(secondShuffle, pickSeed);
            }
            finally
            {
                HistoryPeople.Generating--;
            }
            if (x == null || !x.Equals(y)) problems.Add($"one seed picked the names {x} and {y} in history (PawnBioAndNameGenerator.TryGetRandomUnusedSolidName hook)");
            if (Find.World == null)
            {
                problems.Add("history-twice: no world is available for the world-creation name probe");
                return;
            }
            World before = Current.CreatingWorld;
            Current.CreatingWorld = Find.World;
            try
            {
                x = PickName(firstShuffle, pickSeed);
                y = PickName(secondShuffle, pickSeed);
            }
            finally
            {
                Current.CreatingWorld = before;
            }
            if (x == null || !x.Equals(y)) problems.Add($"one seed picked the names {x} and {y} while a world is created (PawnBioAndNameGenerator.TryGetRandomUnusedSolidName hook)");
        }

        /// <summary>The solid name one seed picks after this shuffle of the lists.</summary>
        private static NameTriple PickName(int shuffle, int pickSeed)
        {
            HistoryPeople.OrderSolidNames(); // the shuffle starts from a known order, so the probe does the same in every run
            Rand.PushState(shuffle);
            try
            {
                foreach (GenderPossibility g in System.Enum.GetValues(typeof(GenderPossibility))) PawnNameDatabaseSolid.GetListForGender(g).Shuffle();
            }
            finally
            {
                Rand.PopState();
            }
            Rand.PushState(pickSeed);
            try
            {
                return PawnBioAndNameGenerator.TryGetRandomUnusedSolidName(Gender.Female);
            }
            finally
            {
                Rand.PopState();
            }
        }

        /// <summary>Begin's RoundUpIds gives two different pre-history counters one round thing id;
        /// without it the raw ids stay different.</summary>
        private static void ProbeIds()
        {
            if (Find.UniqueIDsManager is not { } ids)
            {
                problems.Add("history-twice: no unique-id manager for the thing-id probe");
                return;
            }
            FieldInfo nextThing = typeof(UniqueIDsManager).GetField("nextThingID", BindingFlags.Instance | BindingFlags.NonPublic);
            MethodInfo round = HarmonyLib.AccessTools.Method(typeof(HistoryPeople), "RoundUpIds", new[] { typeof(int) });
            if (nextThing == null || round == null)
            {
                problems.Add("history-twice: the thing-id counter or its rounding helper is not readable");
                return;
            }
            int before = (int)nextThing.GetValue(ids);
            try
            {
                int Raw(int value)
                {
                    nextThing.SetValue(ids, value);
                    return ids.GetNextThingID();
                }
                int Rounded(int value)
                {
                    nextThing.SetValue(ids, value);
                    round.Invoke(null, new object[] { 1000000 });
                    return ids.GetNextThingID();
                }
                int rawA = Raw(123456), rawB = Raw(654321);
                int roundedA = Rounded(123456), roundedB = Rounded(654321);
                if (rawA == rawB) problems.Add("history-twice: the unrounded id control did not differ");
                if (roundedA != 1000000 || roundedB != 1000000 || roundedA != roundedB)
                    problems.Add($"history-twice: RoundUpIds did not round two starting counters to one id (raw {rawA}/{rawB}, rounded {roundedA}/{roundedB})");
                if (roundedA == rawA || roundedA == rawB)
                    problems.Add("history-twice: the rounded id control did not differ from the raw ids");
                Log.Message($"[LivingWorld:test] history-twice id probe: raw={rawA}/{rawB} rounded={roundedA}/{roundedB}");
            }
            finally
            {
                nextThing.SetValue(ids, before);
            }
        }

        private static HookGuard.Hook PastHook(Type patch)
        {
            foreach ((HookGuard.Hook hook, _) in HookGuard.Past)
                if (hook.Is(patch)) return hook;
            return null;
        }

        private static bool HookOn(HookGuard.Hook hook)
        {
            if (hook?.Target == null) return false;
            var patches = HarmonyLib.Harmony.GetPatchInfo(hook.Target);
            if (patches == null) return false;
            foreach (var prefix in patches.Prefixes)
                if (prefix.PatchMethod == hook.Ours) return true;
            foreach (var postfix in patches.Postfixes)
                if (postfix.PatchMethod == hook.Ours) return true;
            return false;
        }

        private static void WithoutHook(HookGuard.Hook hook, Action body)
        {
            var harmony = new HarmonyLib.Harmony(LivingWorldStartup.HarmonyId);
            try
            {
                hook.TakeOff(harmony);
                body();
            }
            finally
            {
                hook.PutOn(harmony);
            }
        }

        private static (NeededWarmth warmth, float temperature) AskWarmth(MethodInfo method, Pawn pawn, PlanetTile tile)
        {
            PawnGenerationRequest request = Request(pawn.kindDef, pawn.Faction, forceNew: true);
            request.Tile = tile;
            object[] args = { pawn, request, 0f };
            object result = method.Invoke(null, args);
            return ((NeededWarmth)result, (float)args[2]);
        }

        /// <summary>The same pawn and town give the vanilla seasonal answer without the hook and the town-year answer with it.</summary>
        private static void ProbeWarmth()
        {
            HookGuard.Hook hook = PastHook(typeof(Patch_PawnApparelGenerator_HistoryPeople));
            if (hook == null || !HookOn(hook))
            {
                problems.Add("history-twice: the apparel warmth hook is not on");
                return;
            }
            MethodInfo method = HarmonyLib.AccessTools.Method(typeof(PawnApparelGenerator), "ApparelWarmthNeededNow");
            if (method == null)
            {
                problems.Add("history-twice: ApparelWarmthNeededNow is not readable");
                return;
            }
            var tiles = new List<PlanetTile>();
            foreach (Settlement town in Find.WorldObjects.Settlements)
                if (town != null && town.Tile.Valid && !tiles.Contains(town.Tile)) tiles.Add(town.Tile);
            if (currentTile.Valid && !tiles.Contains(currentTile)) tiles.Add(currentTile);
            var pawns = new List<Pawn>();
            foreach (Pawn pawn in strangers)
                if (pawn?.kindDef != null && pawn.def != null) pawns.Add(pawn);
            foreach (Pawn pawn in relatives)
                if (pawn?.kindDef != null && pawn.def != null) pawns.Add(pawn);
            if (pawns.Count == 0)
                foreach (Pawn pawn in PawnsFinder.AllMapsWorldAndTemporary_AliveOrDead.ListFullCopy())
                    if (pawn?.kindDef != null && pawn.def != null) pawns.Add(pawn);
            if (tiles.Count == 0 || pawns.Count == 0)
            {
                problems.Add("history-twice: no pawn and tile for the weather/season probe");
                return;
            }
            var cases = new List<(Pawn pawn, PlanetTile tile)>();
            foreach (Pawn pawn in pawns)
                foreach (PlanetTile tile in tiles)
                    cases.Add((pawn, tile));
            var raw = new List<(NeededWarmth warmth, float temperature)>();
            var hooked = new List<(NeededWarmth warmth, float temperature)>();
            int generating = HistoryPeople.Generating;
            HistoryPeople.Generating++;
            try
            {
                WithoutHook(hook, () =>
                {
                    foreach ((Pawn pawn, PlanetTile tile) in cases) raw.Add(AskWarmth(method, pawn, tile));
                });
                foreach ((Pawn pawn, PlanetTile tile) in cases) hooked.Add(AskWarmth(method, pawn, tile));
                bool different = false;
                for (int i = 0; i < cases.Count; i++)
                {
                    if (raw[i].warmth == hooked[i].warmth && raw[i].temperature == hooked[i].temperature) continue;
                    different = true;
                    Log.Message($"[LivingWorld:test] history-twice warmth probe: {cases[i].pawn.LabelShort} tile={cases[i].tile}; without={raw[i].warmth}/{raw[i].temperature:F2}, with={hooked[i].warmth}/{hooked[i].temperature:F2}");
                    break;
                }
                if (!different) problems.Add("history-twice: no weather/season case differs without the apparel hook");
            }
            finally
            {
                HistoryPeople.Generating = generating;
            }
        }

        /// <summary>A new faction draws from this list: without the scope a colony-only faith remains;
        /// with it that faith is absent and the list is restored.</summary>
        private static void ProbeFaithScope()
        {
            if (!ModsConfig.IdeologyActive)
            {
                Log.Message("[LivingWorld:test] history-twice: faith-scope probe skipped (Ideology off)");
                return;
            }
            if (Find.IdeoManager is not { classicMode: false } manager)
            {
                Log.Message("[LivingWorld:test] history-twice: faith-scope probe skipped (no non-classic ideo manager)");
                return;
            }
            List<Ideo> live = manager.IdeosListForReading;
            var before = new List<Ideo>(live);
            var worlds = new HashSet<Ideo>();
            foreach (Faction faction in Find.FactionManager.AllFactionsListForReading)
                if (!faction.IsPlayer && faction.ideos != null) worlds.UnionWith(faction.ideos.AllIdeos);
            bool oldInDay = HistoryPeople.InDay;
            IDisposable scope = null;
            try
            {
                HistoryPeople.InDay = true;
                scope = HistoryPeople.WorldsFaithsOnly();
                if (scope == null)
                {
                    problems.Add("history-twice: the faith scope did not open");
                    return;
                }
                var during = new List<Ideo>(live);
                Ideo colonyOnly = null;
                Faction player = Faction.OfPlayerSilentFail;
                foreach (Ideo ideo in before)
                {
                    bool playerHolds = player?.ideos != null && player.ideos.Has(ideo);
                    if (!during.Contains(ideo) && playerHolds && !worlds.Contains(ideo))
                    {
                        colonyOnly = ideo;
                        break;
                    }
                }
                if (colonyOnly == null)
                    problems.Add("history-twice: no colony-only faith distinguishes the faith-scope probe");
                else
                    Log.Message($"[LivingWorld:test] history-twice faith-scope probe: without={before.Count}, with={during.Count}, removed={colonyOnly.name}");
            }
            finally
            {
                try { scope?.Dispose(); }
                finally
                {
                    if (!SameIdeos(before, live))
                    {
                        live.Clear();
                        live.AddRange(before);
                        problems.Add("history-twice: the faith scope did not restore the ideo list");
                    }
                    HistoryPeople.InDay = oldInDay;
                }
            }
        }

        private static bool SameIdeos(List<Ideo> a, List<Ideo> b)
        {
            if (a.Count != b.Count) return false;
            for (int i = 0; i < a.Count; i++)
                if (!ReferenceEquals(a[i], b[i])) return false;
            return true;
        }

        /// <summary>With no colony precept requiring scars, vanilla refuses and the history hook lets
        /// a healthy humanlike pawn through.</summary>
        private static void ProbeScars()
        {
            HookGuard.Hook hook = PastHook(typeof(Patch_JobDriver_Scarify_HistoryPeople));
            if (hook == null || !HookOn(hook))
            {
                problems.Add("history-twice: the scarify hook is not on");
                return;
            }
            Faction player = Faction.OfPlayerSilentFail;
            Pawn pawn = null;
            foreach (Pawn candidate in PawnsFinder.AllMapsWorldAndTemporary_AliveOrDead.ListFullCopy())
                if (candidate != null && candidate.RaceProps.Humanlike)
                {
                    pawn = candidate;
                    break;
                }
            if (player == null || pawn == null)
            {
                problems.Add("history-twice: no player and humanlike pawn for the scar probe");
                return;
            }
            FactionIdeosTracker ideos = player.ideos;
            int generating = HistoryPeople.Generating;
            try
            {
                player.ideos = new FactionIdeosTracker(player);
                HistoryPeople.Generating++;
                var answer = new bool[2];
                WithoutHook(hook, () => answer[0] = JobDriver_Scarify.AvailableOnNow(pawn, null));
                answer[1] = JobDriver_Scarify.AvailableOnNow(pawn, null);
                if (answer[0] || !answer[1])
                    problems.Add($"history-twice: scar availability without hook={answer[0]}, with hook={answer[1]}; expected false and true");
            }
            finally
            {
                HistoryPeople.Generating = generating;
                player.ideos = ideos;
            }
        }

        /// <summary>A test-held faith is visible outside history and invisible in it; the override and the day flag are restored.</summary>
        private static void ProbePlayerHolds()
        {
            Ideo ideo = new Ideo();
            Func<Ideo, bool> oldTest = Faiths.TestPlayerHolds;
            bool oldInDay = HistoryPeople.InDay;
            try
            {
                Faiths.TestPlayerHolds = candidate => candidate == ideo;
                HistoryPeople.InDay = false;
                bool outside = Faiths.PlayerHolds(ideo);
                HistoryPeople.InDay = true;
                bool inside = Faiths.PlayerHolds(ideo);
                if (!outside || inside)
                    problems.Add($"history-twice: PlayerHolds outside history={outside}, in history={inside}; expected true and false");
            }
            finally
            {
                Faiths.TestPlayerHolds = oldTest;
                HistoryPeople.InDay = oldInDay;
            }
        }

        /// <summary>Takes a person of the test out of the game. One who came to rule (a hook was gone) stays.</summary>
        private static void Remove(Pawn p)
        {
            if (p == null || p.Dead || p.Discarded || p.Faction?.leader == p) return;
            if (p.Spawned) p.DeSpawn();
            if (Find.WorldPawns.Contains(p)) Find.WorldPawns.RemoveAndDiscardPawnViaGC(p);
            else Find.WorldPawns.PassToWorld(p, PawnDiscardDecideMode.Discard);
        }

        private static ulong ChronicleDigest(LivingWorldComponent comp)
        {
            var sb = new StringBuilder();
            var entries = comp.chronicle?.entries;
            if (entries != null)
            {
                foreach (ChronicleEntry e in entries)
                {
                    sb.Append(e.id).Append('|').Append(e.ticksAbs).Append('|').Append(e.defName)
                      .Append('|').Append(e.text).Append('|').Append(e.causeId).Append('|')
                      .Append(e.factionA).Append('|').Append(e.factionB).Append('|')
                      .Append(e.worldObjectId).Append('|').Append(e.tile).Append('|')
                      .Append(e.involvesPlayer).Append('|').Append(e.placeName).Append('|');
                    if (e.figures != null)
                    {
                        foreach (int f in e.figures) sb.Append(f).Append(',');
                    }
                    sb.Append('\n');
                }
            }
            return Fnv(sb.ToString());
        }

        /// <summary>The world the history leaves. No raw thing ids; collections in their own order, so an order that differs shows too.</summary>
        private static ulong StateDigest(LivingWorldComponent comp)
        {
            var sb = new StringBuilder();
            foreach (Settlement st in Find.WorldObjects.Settlements)
            {
                CompSettlementLife s = st.GetComponent<CompSettlementLife>();
                if (s == null || !s.initialized) continue;
                Add(sb, "town", st.ID, st.Tile.tileId, st.Faction?.loadID ?? -1, st.Label, s.population, s.prosperity, s.garrison, s.unrest, s.foundedTicks,
                    s.originalFactionId, s.occupiedSinceTicks, s.sackedTicks, s.sackSeverity);
                Add(sb, "stock", s.stock);
                Add(sb, "faiths", s.faithKeys, s.faithShares, s.faithMajority);
                Add(sb, "peoples", s.xenoKeys, s.xenoShares);
            }
            foreach (FactionState fs in comp.factionStates)
            {
                Faction f = fs.faction;
                Add(sb, "faction", fs.factionId, f?.Name, f?.def.defName, f?.defeated, fs.treasury, fs.warWeariness, fs.techBonus, fs.techProgress, fs.grievances.Count,
                    fs.retiredYear, fs.darkAgeUntilTick, fs.townsAtWindowStart, fs.poorYears, fs.capitalFellTick, fs.lastLeaderName);
                foreach (FactionTraitDef t in fs.traits) Add(sb, "trait", t.defName);
                Add(sb, "rule", fs.house, fs.houseGenerations, (int)fs.goal, fs.goalTargetId, fs.goalSince, fs.goalProgress, fs.rulerAgeDays);
                foreach (RulerTraitDef t in fs.rulerTraits) Add(sb, "temper", t.defName);
                if (f?.leader is not { } leader) continue;
                Add(sb, "ruler", leader.Name?.ToStringFull, leader.kindDef?.defName, (int)leader.gender, leader.ageTracker.AgeBiologicalTicks / GenDate.TicksPerDay,
                    leader.genes?.Xenotype?.defName, leader.story?.Childhood?.defName, leader.story?.Adulthood?.defName);
                if (leader.story?.traits != null)
                    foreach (Trait t in leader.story.traits.allTraits) Add(sb, "ruler trait", t.def.defName, t.Degree);
            }
            for (int i = 0; i < comp.factionStates.Count; i++)
            {
                Faction a = comp.factionStates[i].faction;
                for (int j = i + 1; j < comp.factionStates.Count; j++)
                {
                    Faction b = comp.factionStates[j].faction;
                    if (a == null || b == null || !a.HasGoodwill || !b.HasGoodwill) continue;
                    Add(sb, "goodwill", a.loadID, b.loadID, a.GoodwillWith(b), (int)a.RelationKindWith(b));
                }
            }
            foreach (War w in comp.wars)
                Add(sb, "war", w.id, w.factionA, w.factionB, w.nameA, w.nameB, w.startTicks, w.endTicks, w.ended, w.score, w.battles, w.cause, w.ancient, w.chronicleId, w.armsA, w.armsB);
            foreach (PairValue l in comp.tradeLinks) Add(sb, "trade", l.a, l.b, l.value);
            foreach (RoadEdge e in comp.roadState.edges) Add(sb, "edge", e.key, e.baseline, e.written, e.player);
            foreach (RoadRoute r in comp.roadState.routes)
                Add(sb, "route", r.id, r.factionId, r.builderId, r.otherId, r.def, r.next, (int)r.state, r.condition, r.decaying, r.paid);
            foreach (KeyValuePair<long, float> t in comp.roadState.traffic) Add(sb, "traffic", t.Key, t.Value);
            foreach (LegendRecord l in comp.legends)
                Add(sb, "legend", l.id, l.year, l.day, (int)l.kind, l.factionA, l.factionB, l.tile, l.nameA, l.nameB, l.place, l.detail, l.outgoingRuler, l.incomingRuler, l.causeId, l.weight);
            return Fnv(sb.ToString());
        }

        /// <summary>One line of the digest: numbers by their exact value whatever the machine's culture, floats by their bits, lists item by item.</summary>
        private static void Add(StringBuilder sb, string what, params object[] values)
        {
            sb.Append(what);
            foreach (object v in values) AddValue(sb.Append('|'), v);
            sb.Append('\n');
        }

        private static void AddValue(StringBuilder sb, object v)
        {
            if (v is float x) sb.Append(System.BitConverter.SingleToInt32Bits(x).ToString("x8"));
            else if (v is System.Collections.IEnumerable list and not string)
                foreach (object item in list) AddValue(sb.Append(','), item);
            else sb.Append(System.FormattableString.Invariant($"{v}"));
        }

        private static ulong Fnv(string s)
        {
            ulong h = 14695981039346656037UL;
            foreach (byte b in Encoding.UTF8.GetBytes(s)) { h ^= b; h *= 1099511628211UL; }
            return h;
        }
    }
}
