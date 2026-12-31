using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Verse;

namespace LivingWorld.Testing;

/// <summary>
/// Plan reeve-census: one arm of the comparison of specs/storyteller-reeve.md sections 7 and 9. A named save of a colony with big threats on is played as it is, nothing forced and no
/// travel shortened: first LIVINGWORLD_REEVE_OFFSET days under Cassandra in either arm (the start offset), then the rest under LIVINGWORLD_STORYTELLER (Cassandra or LW_Reeve), which is
/// what is counted: each date of a storyteller's own trader and visitor slots and what became of it, who sent each group and each raid, out of how many factions, from which town, whether it
/// walked or came at once, what arrived, and how the colony stands. It ends with one summary line; tools/reeve-census.sh plays both arms at three offsets and sets them side by side.
/// It only watches what the game does anyway: no draws, no letters, no question to an incident worker, nothing saved.
/// </summary>
internal static class ReeveCensus
{
    private const string Tag = "[LivingWorld:reeve-census] ";
    /// <summary>Who sent it: a storyteller's comp for traders and visitors, her first days' groups, any other comp of hers, a quest, the game's queue (a raid of revenge), an invited relative in
    /// place of a visitor slot, or nobody of these: the daily check of <see cref="Neighbours"/>.</summary>
    private static readonly string[] Sources = { "storyteller", "intro", "othercomp", "quest", "queued", "invited", "neighbours" };
    private static readonly string[] Kinds = { "traders", "visitors", "raids" };

    internal static bool Enabled { get; private set; }

    private static StorytellerDef arm;
    private static int offset, begin, armTick = -1, lastDay = -1, tiesDay = -1, exposedHours, closedDays, gatedBefore, colonistsStart;
    private static float wealthStart;
    /// <summary>The source of the incident the storyteller is firing now; null outside of it.</summary>
    private static string firing;
    /// <summary>A commerce slot of the storyteller is asking for its incidents now.</summary>
    private static bool asking;
    /// <summary>The choice of a faction in the incident being fired: how many were drawn from, and how many of them the incident's worker takes. -1: nobody chose, or not where we look.</summary>
    private static int pool = -1, legal = -1;
    internal static (int Pool, int Legal) LastChoice => (pool, legal);
    /// <summary>The numbers at the first wipe or at the end of the run, whichever comes first; nothing is counted after it.</summary>
    private static string summary;
    private static Ledger ledger = new Ledger();
    private static readonly List<float> tiles = new List<float>(), ties = new List<float>();
    private static readonly List<int> towns = new List<int>();
    private static readonly List<string> problems = new List<string>();

    private static bool Counting => armTick >= 0 && summary == null;

    internal static void Register()
    {
        Watch();
        AutoTest.OnBegin.Add(Begin);
        AutoTest.Hourly.Add(Hour);
        AutoTest.AfterReload.Add(() => CheckArm("after the reload"));
        AutoTest.Checks.Add(End);
    }

    /// <summary>Patched here and not by an attribute: no other plan and no player has these.</summary>
    private static Harmony Watch()
    {
        Enabled = true;
        var harmony = new Harmony(LivingWorldStartup.HarmonyId + ".reevecensus");
        harmony.Patch(AccessTools.DeclaredMethod(typeof(Storyteller), nameof(Storyteller.TryFire)),
            prefix: new HarmonyMethod(AccessTools.DeclaredMethod(typeof(ReeveCensus), nameof(Firing))) { priority = Priority.First },
            postfix: new HarmonyMethod(AccessTools.DeclaredMethod(typeof(ReeveCensus), nameof(Tried))));
        harmony.Patch(AccessTools.DeclaredMethod(typeof(StoryState), nameof(StoryState.Notify_IncidentFired)),
            postfix: new HarmonyMethod(AccessTools.DeclaredMethod(typeof(ReeveCensus), nameof(Fired))));
        foreach (Type comp in new[] { typeof(StorytellerComp_FactionInteraction), typeof(StorytellerComp_LW_Commerce) })
            harmony.Patch(AccessTools.DeclaredMethod(comp, nameof(StorytellerComp.MakeIntervalIncidents)), postfix: new HarmonyMethod(AccessTools.DeclaredMethod(typeof(ReeveCensus), nameof(Slots))));
        harmony.Patch(AccessTools.DeclaredMethod(typeof(IncidentWorker), nameof(IncidentWorker.CanFireNow)),
            postfix: new HarmonyMethod(AccessTools.DeclaredMethod(typeof(ReeveCensus), nameof(Asked))));
        harmony.Patch(AccessTools.DeclaredMethod(typeof(IncidentWorker_PawnsArrive), "CandidateFactions"),
            postfix: new HarmonyMethod(AccessTools.DeclaredMethod(typeof(ReeveCensus), nameof(Candidates))));
        return harmony;
    }

    /// <summary>Watches one act in another plan and gives what was counted (<see cref="ReeveCensusChecks"/>).</summary>
    internal static Ledger During(Action act)
    {
        if (Enabled) throw new InvalidOperationException("the census is running");
        Harmony harmony = null;
        try
        {
            harmony = Watch();
            ledger = new Ledger();
            armTick = Find.TickManager.TicksGame;
            act();
            return ledger;
        }
        finally
        {
            harmony?.UnpatchAll(harmony.Id);
            Enabled = false;
            armTick = tiesDay = -1;
            ledger = new Ledger();
            ties.Clear();
            towns.Clear();
        }
    }

    /// <summary>Refuses a save or a setup the comparison says nothing about, before a day is played (what is thrown here ends the run as failed).</summary>
    private static void Begin()
    {
        string name = Environment.GetEnvironmentVariable("LIVINGWORLD_STORYTELLER");
        arm = name.NullOrEmpty() ? null : DefDatabase<StorytellerDef>.GetNamedSilentFail(name);
        if (arm == null || arm != StorytellerDefOf.Cassandra && !Reeve.Is(arm)) throw new InvalidOperationException($"reeve-census: LIVINGWORLD_STORYTELLER must be Cassandra or {Reeve.DefName}, not '{name}'");
        string days = Environment.GetEnvironmentVariable("LIVINGWORLD_REEVE_OFFSET");
        if (!days.NullOrEmpty() && !int.TryParse(days, out offset) || offset < 0 || offset >= AutoTest.Days) throw new InvalidOperationException($"reeve-census: LIVINGWORLD_REEVE_OFFSET '{days}' is no number of days below the run's {AutoTest.Days}");
        Difficulty difficulty = Find.Storyteller.difficulty;
        if (!difficulty.allowBigThreats || difficulty.threatScale <= 0f) throw new InvalidOperationException("reeve-census: the save has no big threats, so it says nothing about raids");
        if (Colonists() == 0 || !Find.Maps.Any(m => m.IsPlayerHome)) throw new InvalidOperationException("reeve-census: the save has no colony with people in it");
        if (StorytellerUtility.AllyIncidentFraction(fullAlliesOnly: false) <= 0f) throw new InvalidOperationException("reeve-census: no faction is friendly, so no storyteller sends traders or visitors");
        if (!LivingWorldMod.Settings.worldParties) throw new InvalidOperationException("reeve-census: parties on the world map are off in the settings, so the neighbours send nobody");
        begin = Find.TickManager.TicksGame;
        // The same days before the switch in both arms, whoever the save was played with.
        ReeveChecks.Choose(StorytellerDefOf.Cassandra);
        Report($"setup save={AutoTest.LoadSaveName} arm={arm.defName} offset={offset} days={AutoTest.Days} difficulty={Find.Storyteller.difficultyDef?.defName} threatScale={F(difficulty.threatScale)} traffic={LivingWorldMod.Settings.worldTraffic}");
        if (offset == 0) StartArm();
    }

    private static void StartArm()
    {
        ReeveChecks.Choose(arm);
        armTick = Find.TickManager.TicksGame;
        gatedBefore = Neighbours.StatGated;
        colonistsStart = Colonists();
        wealthStart = Wealth();
        Report($"start arm={arm.defName} colonists={colonistsStart} wealth={F(wealthStart)}");
    }

    private static void Hour()
    {
        int now = Find.TickManager.TicksGame;
        if (armTick < 0 && now - begin >= offset * GenDate.TicksPerDay) StartArm();
        if (!Counting) return;
        if (Colonists() == 0)
        {
            Report($"wiped after {F((now - armTick) / (float)GenDate.TicksPerDay)} days: nothing is counted from here");
            Close(survived: false);
            return;
        }
        exposedHours++;
        ReadTies();
        int day = now / GenDate.TicksPerDay;
        if (day == lastDay) return;
        lastDay = day;
        CheckArm($"day {day}");
        // The game's ally shutdown: with no friendly faction left neither storyteller's slots ask for anything, so no refusal would tell.
        if (StorytellerUtility.AllyIncidentFraction(fullAlliesOnly: false) <= 0f) closedDays++;
    }

    /// <summary>The ties The Reeve herself went by today, once a day: does the curve move at all for this colony? Under Cassandra nobody counts them, and counting them for the report alone
    /// would ask the incident workers a second time.</summary>
    internal static void ReadTies()
    {
        int day = Find.TickManager.TicksGame / GenDate.TicksPerDay;
        if (day == tiesDay || Tuning.T == null || Neighbourhood.Home is not { } home || !Reeve.CountedToday(home, out Reeve.Ties today)) return;
        tiesDay = day;
        ties.Add(today.Factor(Tuning.T));
        towns.Add(today.towns);
    }

    /// <summary>The towns that could send somebody, as the daily check of <see cref="Neighbours"/> has just listed them (it does so only on the days it may send).</summary>
    internal static void Reached(int able)
    {
        if (Counting) towns.Add(able);
    }

    private static void CheckArm(string when)
    {
        StorytellerDef wanted = armTick < 0 ? StorytellerDefOf.Cassandra : arm;
        if (Find.Storyteller.def != wanted && problems.Count < 5) problems.Add($"reeve-census: {when} the storyteller is {Find.Storyteller.def?.defName ?? "none"}, not {wanted?.defName}");
    }

    // ---- What is watched ------------------------------------------------------------------------

    /// <summary>What was sent and what came of it, apart from the game, so that the checks can keep one of their own (<see cref="ReeveCensusChecks"/>).</summary>
    internal sealed class Ledger
    {
        private readonly Dictionary<string, int> counts = new Dictionary<string, int>();
        /// <summary>Groups on the road by the party's id, which the halfway save and reload keeps; what they are and who sent them.</summary>
        private readonly Dictionary<int, (string Kind, string Source)> walking = new Dictionary<int, (string Kind, string Source)>();
        /// <summary>The factions whose traders, and whose visitors, came to the colony. A group lost on the way brought no variety.</summary>
        internal readonly HashSet<int> merchants = new HashSet<int>(), guests = new HashSet<int>();
        /// <summary>The points raids came with, after what the game takes off for their way of arriving: the storyteller's own ones, and those of quests, revenge and other mods.</summary>
        internal readonly List<float> raids = new List<float>(), otherRaids = new List<float>();

        /// <summary>How often each faction was chosen to send traders or visitors, and each town a group set out from (-1: straight to the map, from no town).</summary>
        internal readonly Dictionary<int, int> chosen = new Dictionary<int, int>(), origins = new Dictionary<int, int>();
        /// <summary>How many factions each choice had, where one was made and seen.</summary>
        internal readonly List<int> choices = new List<int>();

        internal void Chose(int faction, int origin, int legal)
        {
            chosen[faction] = chosen.GetValueOrDefault(faction) + 1;
            origins[origin] = origins.GetValueOrDefault(origin) + 1;
            if (legal >= 0) choices.Add(legal);
        }

        internal void Count(string what) => counts[what] = Of(what) + 1;
        internal int Of(string what) => counts.GetValueOrDefault(what);

        /// <summary>An incident went off. <paramref name="party"/>: the party that walks, null when the group is there at once. <paramref name="nobody"/>: the game called it done and sent no one.</summary>
        internal void Sent(string kind, string source, int? party, int faction, float points, bool nobody = false)
        {
            Count($"{kind}.{source}");
            if (nobody) Count(kind + ".nobody");
            else if (party is { } id)
            {
                Count(kind + ".walked");
                walking[id] = (kind, source);
            }
            else
            {
                Count(kind + ".direct");
                Came(kind, source, faction, points);
            }
        }

        /// <summary>A party is there: what it was sent as, null for one that is not counted.</summary>
        internal string Arrived(int party, int faction, float points)
        {
            if (!walking.Remove(party, out var group)) return null;
            Came(group.Kind, group.Source, faction, points);
            return $"{group.Kind} source={group.Source}";
        }

        private void Came(string kind, string source, int faction, float points)
        {
            Count(kind + ".arrived");
            if (kind == "raids") (source == "storyteller" ? raids : otherRaids).Add(points);
            else (kind == "traders" ? merchants : guests).Add(faction);
        }

        /// <summary>The end of the counting: whoever is not there is on the road or lost.</summary>
        internal void Close(HashSet<int> onRoad)
        {
            foreach (var (id, group) in walking) Count(group.Kind + (onRoad.Contains(id) ? ".onroad" : ".lost"));
        }
    }

    private static string KindOf(IncidentDef def) =>
        def == IncidentDefOf.TraderCaravanArrival ? "traders" : def == IncidentDefOf.VisitorGroup ? "visitors" : def == IncidentDefOf.RaidEnemy ? "raids" : null;

    private static void Slots(ref IEnumerable<FiringIncident> __result) => __result = Slot(__result);

    /// <summary>The slot's own incidents, one by one as the game takes them; what is asked in between is asked by the slot.</summary>
    internal static IEnumerable<FiringIncident> Slot(IEnumerable<FiringIncident> incidents)
    {
        using IEnumerator<FiringIncident> next = incidents.GetEnumerator();
        while (true)
        {
            bool more;
            asking = true;
            try { more = next.MoveNext(); }
            finally { asking = false; }
            if (!more) yield break;
            yield return next.Current;
        }
    }

    /// <summary>A date of the storyteller's own trader or visitor slot fell on now, and the worker said whether it can be. A no ends it before <see cref="Storyteller.TryFire"/>.</summary>
    private static void Asked(IncidentWorker __instance, bool __result)
    {
        if (!asking || !Counting || KindOf(__instance.def) is not { } kind) return;
        ledger.Count(kind + ".slots");
        if (__result) return;
        ledger.Count(kind + ".barred");
        Report($"barred {kind}");
    }

    /// <summary>The factions the game draws from, when it chooses the sender itself. They are counted as it goes through them; it asks more than once and draws from the last.</summary>
    private static void Candidates(ref IEnumerable<Faction> __result)
    {
        if (Counting && firing != null) __result = Counted(__result);
    }

    private static IEnumerable<Faction> Counted(IEnumerable<Faction> factions)
    {
        int seen = 0;
        foreach (Faction f in factions)
        {
            seen++;
            yield return f;
        }
        pool = legal = seen;
    }

    /// <summary>The factions <see cref="Locality.TryPick"/> draws from. It asks <paramref name="accepts"/> once for each anyway, and those answers are counted.</summary>
    internal static Predicate<Faction> Choosing(int candidates, Predicate<Faction> accepts)
    {
        pool = candidates;
        legal = accepts == null ? candidates : 0;
        return accepts == null ? null : f =>
        {
            bool takes = accepts(f);
            if (takes) legal++;
            return takes;
        };
    }

    /// <summary>Before The Reeve's own prefix, which may send an invited relative instead and announce them from there.</summary>
    private static void Firing(FiringIncident fi, bool queued)
    {
        pool = legal = -1;
        firing = queued ? "queued" : fi?.sourceQuestPart != null ? "quest" : fi?.source switch
        {
            StorytellerComp_FactionInteraction or StorytellerComp_LW_Commerce => "storyteller",
            StorytellerComp_ClassicIntro => "intro",
            // The storyteller's ordinary raids are of comps of several types.
            not null when fi.def == IncidentDefOf.RaidEnemy => "storyteller",
            _ => "othercomp"
        };
    }

    private static void Tried(FiringIncident fi, bool __result)
    {
        string source = firing;
        firing = null;
        if (!Counting || __result || KindOf(fi?.def) is not { } kind) return;
        ledger.Count(kind + ".refused");
        Report($"refused {kind} source={source} pool={pool} legal={legal}");
    }

    /// <summary>The game's own note that an incident went off. A group that walks is still on the way then: its party holds the request.</summary>
    private static void Fired(StoryState __instance, FiringIncident fi)
    {
        if (!Counting || fi?.def == null || fi.parms == null || fi.parms.forced || fi.parms.target != __instance.Target) return;
        if (fi.def.category == IncidentCategoryDefOf.ThreatBig) ledger.Count("threats.big");
        else if (fi.def.category == IncidentCategoryDefOf.ThreatSmall) ledger.Count("threats.small");
        if (KindOf(fi.def) is not { } kind) return;
        string source = firing == null ? "neighbours" : fi.source == null && firing == "storyteller" ? "invited" : firing;
        WorldParty party = WorldParty.All.FirstOrDefault(p => p.deferredParms == fi.parms);
        // The game's own test (IncidentWorker.TryExecute): with nobody of the colony on the map such an incident is done, and nobody comes.
        bool nobody = party == null && fi.def.requireColonistsPresent && fi.parms.target is Map { mapPawns.FreeColonistsSpawnedCount: 0 };
        int faction = fi.parms.faction?.loadID ?? -1;
        ledger.Sent(kind, source, party?.ID, faction, fi.parms.points, nobody);
        float distance = -1f;
        if (kind != "raids" && !nobody) ledger.Chose(faction, party?.originId ?? -1, firing == null ? -1 : legal);
        if (kind != "raids" && party?.Origin is { } town && fi.parms.target is Map map) tiles.Add(distance = Find.WorldGrid.ApproxDistanceInTiles(town.Tile, map.Tile));
        Report($"fired {kind} source={source} way={(nobody ? "nobody" : party == null ? "direct" : "walked")} faction={faction} pool={(firing == null ? -1 : pool)} legal={(firing == null ? -1 : legal)} origin={party?.originId ?? -1} party={party?.ID ?? -1} tiles={F(distance)} points={F(fi.parms.points)}");
    }

    /// <summary>A party that walked to the colony is there (<see cref="Bridge"/>), a raid with the points the game adjusted on arrival. Those the colony asked for are not among the ones counted.</summary>
    internal static void Arrived(WorldParty party, float points)
    {
        if (!Counting || party == null) return;
        int faction = party.Faction?.loadID ?? -1;
        if (ledger.Arrived(party.ID, faction, points) is { } what) Report($"arrived {what} faction={faction} party={party.ID} points={F(points)}");
    }

    // ---- The summary ----------------------------------------------------------------------------

    /// <summary>The summary line, key=value throughout for tools/reeve-census.sh. Lists stay lists, as medians and the number of different senders cannot be added up over the offsets.</summary>
    private static void Close(bool survived)
    {
        ledger.Close(new HashSet<int>(WorldParty.All.Where(p => p.phase == PartyPhase.Outbound).Select(p => p.ID)));
        var line = new List<string> { $"summary arm={arm.defName}", $"offset={offset}", $"exposed={F(exposedHours / (float)GenDate.HoursPerDay)}", $"survived={(survived ? 1 : 0)}" };
        foreach (string kind in Kinds)
            foreach (string what in Sources.Concat(new[] { "slots", "barred", "refused", "nobody", "walked", "direct", "arrived", "lost", "onroad" }))
                line.Add($"{kind}.{what}={ledger.Of($"{kind}.{what}")}");
        line.Add($"threats.big={ledger.Of("threats.big")}");
        line.Add($"threats.small={ledger.Of("threats.small")}");
        line.Add($"merchants={string.Join(",", ledger.merchants.OrderBy(i => i))}");
        line.Add($"guests={string.Join(",", ledger.guests.OrderBy(i => i))}");
        line.Add($"chosen={Times(ledger.chosen)}");
        line.Add($"origins={Times(ledger.origins)}");
        line.Add($"legal={string.Join(",", ledger.choices)}");
        line.Add($"closeddays={closedDays}");
        line.Add($"tiles={Values(tiles)}");
        line.Add($"raidpoints={Values(ledger.raids)}");
        line.Add($"otherraidpoints={Values(ledger.otherRaids)}");
        line.Add($"connectedness={Values(ties)}");
        line.Add($"towns={string.Join(",", towns)}");
        line.Add($"gated={Neighbours.StatGated - gatedBefore}");
        line.Add($"colonists={colonistsStart}>{Colonists()}");
        line.Add($"wealth={F(wealthStart)}>{F(Wealth())}");
        line.Add($"adaptdays={F(Find.StoryWatcher.watcherAdaptation.AdaptDays)}");
        summary = string.Join(" ", line);
        Report(summary);
    }

    /// <summary>What must hold in any world. How the arms compare is read from the summaries and never judged here: few visits or a lost colony are results.</summary>
    private static IEnumerable<string> End()
    {
        if (armTick < 0) problems.Add("reeve-census: the arm never began");
        else if (summary == null) Close(survived: Colonists() > 0);
        int gated = Neighbours.StatGated - gatedBefore, sent = ledger.Of("traders.neighbours") + ledger.Of("visitors.neighbours");
        if (armTick >= 0 && Reeve.Is(arm) && (sent > 0 || gated == 0 && exposedHours >= 2 * GenDate.HoursPerDay)) problems.Add($"reeve-census: under The Reeve the neighbours sent {sent} groups of their own and stood down {gated} times");
        if (armTick >= 0 && !Reeve.Is(arm) && gated != 0) problems.Add($"reeve-census: under Cassandra the neighbours stood down {gated} times");
        return problems;
    }

    /// <summary>The living free colonists wherever they are: a colony whose people all travel is not lost.</summary>
    internal static int Colonists() => PawnsFinder.AllMapsCaravansAndTravellingTransporters_Alive_FreeColonists.Count;
    private static float Wealth() => Find.Maps.Where(m => m.IsPlayerHome).Sum(m => m.wealthWatcher.WealthTotal);
    private static string F(float value) => FormattableString.Invariant($"{value:F2}");
    private static string Times(Dictionary<int, int> counted) => string.Join(",", counted.OrderBy(c => c.Key).Select(c => $"{c.Key}*{c.Value}"));
    private static string Values(List<float> values) => string.Join(",", values.Select(F));
    private static void Report(string line) => Log.Message($"{Tag}tick={Find.TickManager.TicksGame} {line}");
}
