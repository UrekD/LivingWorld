using System;
using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace LivingWorld
{
    /// <summary>
    /// The people of the pre-landing history follow from the world's seed alone, whoever was there before it. A history on the site page runs before the map
    /// exists: only the starting colonists and their kin can be there, and only without Ideology (with it they are made on the ideoligion page, after the history).
    /// A history on the first live tick finds the colony's map as well, and vanilla seeds parts of that map (<c>Map.NextGenSeed</c>) with <c>System.HashCode</c>,
    /// which .NET salts anew in every process: the number of things and the people on it (corpses, their kin) differ from run to run of one seed. A pawn generated
    /// in history could meet all of them, and the colony itself, in seven ways, each closed here:
    /// <list type="bullet">
    /// <item>its thing id, which vanilla seeds parts of a pawn from: history starts at a round id (<see cref="Begin"/>);</item>
    /// <item>a world pawn taken again in its place: history always makes a new person;</item>
    /// <item>kin and names in use, read from every pawn of the game: only history's own people count, in the order of their ids. Not even the leaders the world
    /// was created with: they come from the seed, but some of their kin stand on the map or among the colonists. So an heir is never kin to a starting leader, and may (rarely) get the name of one;</item>
    /// <item>the weather they dress for, vanilla's from the colony's site and season: a town of their own faction instead (<see cref="HomeTile"/>), over the whole year;</item>
    /// <item>the faith of a new faction, which vanilla may pick from the colony's own: only the faiths of the world's factions (<see cref="WorldsFaithsOnly"/>);</item>
    /// <item>the scars their faith asks for, which vanilla leaves out unless the colony's faith asks for scars too: their own faith decides;</item>
    /// <item>the solid names, a list vanilla shuffles in place on every pick: put in order first.</item>
    /// </list>
    /// The seed generated again after Back on the new-game pages counts its ids from where the first world did (<see cref="BeginWorld"/>). A starting leader's own kin on the map are <see cref="Rulers.Mortal(Pawn, bool)"/>'s affair. Rand's own position is <see cref="WorldHistory"/>'s. Nothing here runs in play, nor in the inert test run (<see cref="Tuning.Inert"/>).
    /// </summary>
    internal static class HistoryPeople
    {
        /// <summary>Above every id a map's generation reaches, so history starts at the same id whatever was made before it.</summary>
        private const int HistoryIdStep = 1000000;
        /// <summary>Above the ideoligions a player makes before the landing.</summary>
        private const int IdeoIdStep = 100;
        /// <summary>Above vanilla's random start of the counter (0 to 999).</summary>
        private const int WorldIdStep = 1000;

        private static readonly FieldInfo nextThingId = Counter("nextThingID");
        // What a world and its history are numbered by: vanilla seeds parts of a pawn from its thing id, and the days read the ids of factions, towns and ideoligions.
        private static readonly FieldInfo nextIdeoId = Counter("nextIdeoID");
        private static readonly FieldInfo[] worldCounters = { nextThingId, Counter("nextFactionID"), Counter("nextWorldObjectID"), nextIdeoId };
        private static readonly Comparison<Pawn> ById = (a, b) => a.thingIDNumber.CompareTo(b.thingIDNumber);
        private static readonly Predicate<Pawn> Outsider = p => p.thingIDNumber < firstId;
        private static int firstId, firstIdeoId;
        // The counters as the first world of a new game found them, and whose they are.
        private static UniqueIDsManager countersOf;
        private static int[] firstCounters;
        // What the hooks below did in the running history. A ruler made takes at least one call of the first two, so fewer calls mean a hook the runtime lost (see HookGuard).
        private static int generationCalls, peopleCalls, nameCalls;

        /// <summary>A day of history is being simulated (<see cref="WorldHistory"/> sets it around the day and clears it whatever happens).</summary>
        internal static bool InDay;
        /// <summary>Pawn generations under way within a day of history (they nest: a ruler's parents).</summary>
        internal static int Generating;
        /// <summary>The thing id counter as history found it (tests: it tells whether two worlds had other things made before their histories).</summary>
        internal static int IdBefore { get; private set; }
        /// <summary>The thing id counter as the creation of the last world found it (tests, like <see cref="IdBefore"/>).</summary>
        internal static int WorldIdBefore { get; private set; }
        /// <summary>The first thing id of history: whoever has a lower one was there before it.</summary>
        internal static int FirstId => firstId;
        /// <summary>The rulers made in the running or last history, counted where they are asked for and not by a hook.</summary>
        internal static int RulersMade { get; private set; }
        /// <summary>The hook calls of the running or last history, for the log.</summary>
        internal static string HookCalls => $"{generationCalls}/{peopleCalls}/{nameCalls}";
        /// <summary>Thing ids handed out since history started (tests).</summary>
        internal static int IdsUsed => NextId() - firstId;

        /// <summary>History is about to start: its thing ids begin at the next million, and the hooks' calls are counted from here.</summary>
        internal static void Begin()
        {
            InDay = false;
            Generating = 0;
            RulersMade = generationCalls = peopleCalls = nameCalls = 0;
            IdBefore = firstId = NextId();
            if (Tuning.Inert) return;
            RoundUpIds(HistoryIdStep);
            firstId = NextId();
            firstIdeoId = RoundUp(nextIdeoId, IdeoIdStep);
        }

        /// <summary>A world is about to be created: vanilla starts the counter at random, and the leaders made with the world take their ids from it.</summary>
        internal static void BeginWorld()
        {
            WorldIdBefore = NextId();
            if (Tuning.Inert) return;
            CountFromFirstWorld();
            RoundUpIds(WorldIdStep);
        }

        /// <summary>
        /// Back on the new-game pages and another world: the game is the same one, so its counters go on from the world just dropped. They are set back to where that game's first world
        /// found them. Only while the game has neither a world nor a map: everybody who bore one of these ids went with the old world, and so do the records the game keeps of its
        /// discarded people by thing id, or a new person would be taken for an old one.
        /// </summary>
        private static void CountFromFirstWorld()
        {
            if (Current.Game is not { World: null } game || game.Maps.Count > 0 || Find.UniqueIDsManager is not { } ids) return;
            if (!ReferenceEquals(countersOf, ids))
            {
                countersOf = ids;
                firstCounters = Array.ConvertAll(worldCounters, f => f?.GetValue(ids) is int next ? next : 0);
                return;
            }
            if (Array.IndexOf(worldCounters, null) >= 0) LWLog.Warning("not all of the game's id counters were found: the seed generated again may give another history");
            for (int i = 0; i < worldCounters.Length; i++) worldCounters[i]?.SetValue(ids, firstCounters[i]);
            game.relationshipRecords = new RelationshipRecords();
        }

        /// <summary>The faction asked for a ruler. In history the ruler is counted, as the measure the hooks' calls are held against.</summary>
        internal static void Notify_RulerMade(Faction f)
        {
            if (!SimClock.InHistory || Tuning.Inert) return;
            // A ruler taken from a map or without kin and names (a modded race) need not pass the hooks.
            if (f?.leader is not { } ruler || !ruler.RaceProps.Humanlike || f.def.generateNewLeaderFromMapMembersOnly) return;
            RulersMade++;
        }

        /// <summary>Where a person of history dresses for the weather and the pollution: a town of their faction. Vanilla asks the colony's site, which the seed does not decide.</summary>
        internal static PlanetTile HomeTile(Faction faction)
        {
            PlanetTile any = PlanetTile.Invalid;
            foreach (Settlement town in Find.WorldObjects.Settlements)
            {
                if (town.Faction == null || town.Faction.IsPlayer) continue;
                if (town.Faction == faction) return town.Tile;
                if (!any.Valid) any = town.Tile;
            }
            return any;
        }

        /// <summary>A call of a hook within a day of history: the generation of a person, the list of every pawn, a pick among the solid names.</summary>
        internal static void CountGeneration() => generationCalls++;
        internal static void CountPeople() => peopleCalls++;
        internal static void CountName() => nameCalls++;

        /// <summary>
        /// The hooks that stayed away in the last history, or null. Measured against the rulers made: each is generated once at least, and vanilla reads the list of every pawn
        /// for their kin. The name hook need not run (a culture's name maker or a full biography names a ruler without it): <see cref="HookGuard.AskPast"/> asks it.
        /// </summary>
        internal static string SilentHooks()
        {
            if (Tuning.Inert) return null;
            if (generationCalls < RulersMade) return $"PawnGenerator.GeneratePawn (ran {generationCalls} times for {RulersMade} rulers)"; // the other two act only within it
            return peopleCalls < RulersMade ? $"PawnsFinder.AllMapsWorldAndTemporary_AliveOrDead (ran {peopleCalls} times for {RulersMade} rulers)" : null;
        }

        /// <summary>The landing: one warning when a hook stayed away, since nothing else shows it (the history itself is whole).</summary>
        internal static void WarnSilentHooks()
        {
            if (SilentHooks() is { } silent) LWLog.Warning($"SILENT HOOK in history: {silent}: the same seed may give another history");
        }

        private static FieldInfo Counter(string name) => typeof(UniqueIDsManager).GetField(name, BindingFlags.NonPublic | BindingFlags.Instance);

        /// <summary>The counter goes on from the next multiple of the step; what it stands at then.</summary>
        private static int RoundUp(FieldInfo counter, int step)
        {
            if (counter == null || Find.UniqueIDsManager is not { } ids) return 0;
            int next = ((int)counter.GetValue(ids) / step + 1) * step;
            counter.SetValue(ids, next);
            return next;
        }

        /// <summary>
        /// While a faction is made in history, the game's list of ideoligions holds only those of the world's factions and of history itself. Vanilla lets a new faction share any faith
        /// of the list, and counts them, so the colony's own would decide. Dispose puts the others back in their places. Null (nothing to undo) outside history.
        /// </summary>
        internal static IDisposable WorldsFaithsOnly()
        {
            if (!InDay || Tuning.Inert || !ModsConfig.IdeologyActive || Find.IdeoManager is not { classicMode: false } manager) return null;
            var worlds = new HashSet<Ideo>();
            foreach (Faction f in Find.FactionManager.AllFactionsListForReading)
                if (!f.IsPlayer && f.ideos != null) worlds.UnionWith(f.ideos.AllIdeos);
            return new FaithScope(manager.IdeosListForReading, ideo => ideo.id >= firstIdeoId || worlds.Contains(ideo));
        }

        private sealed class FaithScope : IDisposable
        {
            private readonly List<Ideo> live, before, aside;

            internal FaithScope(List<Ideo> list, Predicate<Ideo> keep)
            {
                live = list;
                before = new List<Ideo>(list);
                aside = list.FindAll(ideo => !keep(ideo));
                live.RemoveAll(aside.Contains);
            }

            public void Dispose()
            {
                List<Ideo> made = live.FindAll(ideo => !before.Contains(ideo));
                before.RemoveAll(ideo => !live.Contains(ideo) && !aside.Contains(ideo));
                live.Clear();
                live.AddRange(before);
                live.AddRange(made);
            }
        }

        private static int NextId() => Find.UniqueIDsManager is { } ids && nextThingId?.GetValue(ids) is int next ? next : 0;

        private static void RoundUpIds(int step)
        {
            if (Find.UniqueIDsManager is not { } ids) return;
            if (nextThingId == null)
            {
                LWLog.Warning("the game's thing id counter was not found: the same seed may give another history");
                return;
            }
            nextThingId.SetValue(ids, (NextId() / step + 1) * step);
        }

        /// <summary>Vanilla's list of every pawn, cut down to the people history may know and ordered by id. The list is refilled on every read, so this one read changes.</summary>
        internal static void OnlyHistorys(List<Pawn> pawns)
        {
            pawns.RemoveAll(Outsider);
            pawns.Sort(ById);
        }

        /// <summary>The solid names in a fixed order, whatever shuffles went before (the lists live as long as the process, across worlds).</summary>
        internal static void OrderSolidNames()
        {
            foreach (GenderPossibility g in Enum.GetValues(typeof(GenderPossibility)))
                PawnNameDatabaseSolid.GetListForGender(g).Sort(CompareNames);
        }

        private static int CompareNames(NameTriple a, NameTriple b)
        {
            int c = string.CompareOrdinal(a.First, b.First);
            if (c == 0) c = string.CompareOrdinal(a.Last, b.Last);
            return c != 0 ? c : string.CompareOrdinal(a.Nick, b.Nick);
        }
    }

    /// <summary>History's people are new people: no world pawn is taken again (the redress pool holds whoever the map's generation left).</summary>
    [HarmonyPatch(typeof(PawnGenerator), nameof(PawnGenerator.GeneratePawn), typeof(PawnGenerationRequest))]
    public static class Patch_PawnGenerator_HistoryPeople
    {
        internal static void Prefix(ref PawnGenerationRequest request, out bool __state)
        {
            if (Testing.DeterminismLog.Enabled) Testing.DeterminismLog.Trace($"generate {request.KindDef?.defName} for {request.Faction?.loadID ?? -1}");
            __state = HistoryPeople.InDay && !Tuning.Inert;
            if (!__state) return;
            if (HistoryPeople.Generating == 0) HookGuard.AskPast();
            HistoryPeople.Generating++;
            HistoryPeople.CountGeneration();
            request.ForceGenerateNewPawn = true;
            if (!request.Tile.Valid) request.Tile = HistoryPeople.HomeTile(request.Faction);
        }

        internal static void Finalizer(Pawn __result, bool __state)
        {
            if (Testing.DeterminismLog.Enabled) Testing.DeterminismLog.Trace($"generated {__result?.thingIDNumber} {__result?.Name?.ToStringFull} {__result?.def.defName}");
            if (__state) HistoryPeople.Generating--;
        }
    }

    /// <summary>The kin and the used names a pawn of history is generated with come from history's own people.</summary>
    [HarmonyPatch(typeof(PawnsFinder), nameof(PawnsFinder.AllMapsWorldAndTemporary_AliveOrDead), MethodType.Getter)]
    public static class Patch_PawnsFinder_HistoryPeople
    {
        internal static void Postfix(List<Pawn> __result)
        {
            if (HookGuard.Asked(typeof(Patch_PawnsFinder_HistoryPeople))) return;
            if (HistoryPeople.Generating == 0)
            {
                if (Testing.DeterminismLog.Enabled && Current.CreatingWorld != null) Testing.DeterminismLog.Trace("people", __result);
                return;
            }
            HistoryPeople.CountPeople();
            HistoryPeople.OnlyHistorys(__result);
            if (Testing.DeterminismLog.Enabled) Testing.DeterminismLog.Trace("people", __result);
        }
    }

    /// <summary>A person of history dresses for the year of their town: vanilla takes the current month, and the date hangs on the landing site.</summary>
    [HarmonyPatch(typeof(PawnApparelGenerator), "ApparelWarmthNeededNow")]
    public static class Patch_PawnApparelGenerator_HistoryPeople
    {
        internal static bool Prefix(Pawn pawn, PawnGenerationRequest request, ref float mapTemperature, ref NeededWarmth __result)
        {
            if (HookGuard.Asked(typeof(Patch_PawnApparelGenerator_HistoryPeople))) return false;
            if (HistoryPeople.Generating == 0 || !request.Tile.Valid) return true;
            mapTemperature = Find.WorldGrid[request.Tile].temperature;
            float least = pawn.def.GetStatValueAbstract(StatDefOf.ComfyTemperatureMin);
            __result = mapTemperature < least - 4f ? NeededWarmth.Warm : mapTemperature > least + 4f ? NeededWarmth.Cool : NeededWarmth.Any;
            if (pawn.kindDef.apparelIgnoreSeasons && !(request.ForceAddFreeWarmLayerIfNeeded && __result == NeededWarmth.Warm)) __result = NeededWarmth.Any;
            return false;
        }
    }

    /// <summary>A person of history gets the scars of their own faith: vanilla first asks whether the colony's faith has any, and the seed does not decide that one.</summary>
    [HarmonyPatch(typeof(JobDriver_Scarify), nameof(JobDriver_Scarify.AvailableOnNow))]
    public static class Patch_JobDriver_Scarify_HistoryPeople
    {
        internal static bool Prefix(Pawn pawn, BodyPartRecord part, ref bool __result)
        {
            if (HookGuard.Asked(typeof(Patch_JobDriver_Scarify_HistoryPeople))) return false;
            if (HistoryPeople.Generating == 0) return true;
            __result = pawn.RaceProps.Humanlike && (part == null || (!pawn.health.WouldDieAfterAddingHediff(HediffDefOf.Scarification, part, 1f)
                && !pawn.health.WouldLosePartAfterAddingHediff(HediffDefOf.Scarification, part, 1f)));
            return false;
        }
    }

    /// <summary>The solid names are in order before a pick for history or for a world being created (its first leaders).</summary>
    [HarmonyPatch(typeof(PawnBioAndNameGenerator), nameof(PawnBioAndNameGenerator.TryGetRandomUnusedSolidName))]
    public static class Patch_PawnBioAndNameGenerator_HistoryPeople
    {
        internal static bool Prefix()
        {
            if (HookGuard.Asked(typeof(Patch_PawnBioAndNameGenerator_HistoryPeople))) return false;
            if (HistoryPeople.Generating > 0) HistoryPeople.CountName();
            if (HistoryPeople.Generating > 0 || (Current.CreatingWorld != null && !Tuning.Inert)) HistoryPeople.OrderSolidNames();
            return true;
        }
    }

    /// <summary>The leaders a world is created with get the same ids for the same seed.</summary>
    [HarmonyPatch(typeof(WorldGenerator), nameof(WorldGenerator.GenerateWorld))]
    public static class Patch_WorldGenerator_HistoryPeople
    {
        internal static void Prefix() => HistoryPeople.BeginWorld();
    }
}
