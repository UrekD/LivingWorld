using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Verse;
using Verse.AI.Group;

namespace LivingWorld.Testing;

/// <summary>
/// Plan coherence-census: what a reader of the chronicle and a player of a young colony get to see. It counts and judges nothing.
/// LIVINGWORLD_COHERENCE=world: every kind of event per year, in the generated past and in the years after the landing, as it is recorded (the chronicle itself forgets old entries, so a
/// count of what is left of the past says nothing), with whom the rulers aim at, how the wars ended and how the towns eat. Only the world ticks: no storyteller, nothing on the colony's map.
/// LIVINGWORLD_COHERENCE=colony: the first days of a colony under LIVINGWORLD_STORYTELLER: the groups that stand on its map (traders, visitors, raids: who and from which town), the letters,
/// quests and incidents. No pawn moves, and every group is sent off within the hour, so the colony neither grows nor suffers and all storytellers see the same one.
/// LIVINGWORLD_SETTINGS_OFF and LIVINGWORLD_HISTORY_YEARS=0 make the plain game of it.
/// </summary>
internal static class CoherenceCensus
{
    private const string Tag = "[LivingWorld:coherence] ";
    private static readonly string Arm = Environment.GetEnvironmentVariable("LIVINGWORLD_COHERENCE") is { Length: > 0 } arm ? arm : "world";
    private static bool World => Arm == "world";

    private static bool running;
    private static int begin, lastDay = -1, year;
    /// <summary>By year (0: the first) and kind, of the past and of the years after the landing.</summary>
    private static readonly SortedDictionary<int, SortedDictionary<string, int>> past = new(), live = new();
    private static readonly HashSet<int> warsOver = new();
    private static readonly List<string> stale = new();
    private static readonly HashSet<int> lords = new();
    private static readonly SortedDictionary<string, int> landed = new(StringComparer.Ordinal), incidents = new(StringComparer.Ordinal), quests = new(StringComparer.Ordinal);

    /// <summary>What the towns of a stretch of time were like, a line per town and day.</summary>
    private struct Towns
    {
        public long days, hungry, famine, atWar;
        public double full, stores, imports, prosperity, people;
    }

    private static Towns towns, townsPast;

    internal static void Register()
    {
        if (Arm is not ("world" or "colony")) throw new InvalidOperationException($"coherence-census: LIVINGWORLD_COHERENCE is world or colony, not '{Arm}'");
        // Patched here and not by an attribute: no other plan and no player has these.
        var harmony = new Harmony(LivingWorldStartup.HarmonyId + ".coherencecensus");
        void Patch(System.Reflection.MethodInfo target, string prefix = null, string postfix = null) => harmony.Patch(target,
            prefix == null ? null : new HarmonyMethod(AccessTools.DeclaredMethod(typeof(CoherenceCensus), prefix)),
            postfix == null ? null : new HarmonyMethod(AccessTools.DeclaredMethod(typeof(CoherenceCensus), postfix)));
        Patch(AccessTools.GetDeclaredMethods(typeof(ChronicleLog)).Single(m => m.Name == "Record" && m.GetParameters()[0].ParameterType == typeof(bool)), postfix: nameof(Recorded));
        Patch(AccessTools.DeclaredMethod(typeof(Narrative), nameof(Narrative.SettlementDay)), prefix: nameof(TownDay));
        Patch(AccessTools.DeclaredMethod(typeof(Pawn), nameof(Pawn.Kill)), prefix: nameof(KeepColonistAlive));
        if (World)
        {
            Patch(AccessTools.DeclaredMethod(typeof(TickList), nameof(TickList.Tick)), prefix: nameof(NotNow));
            Patch(AccessTools.DeclaredMethod(typeof(Map), nameof(Map.MapPreTick)), prefix: nameof(NotNow));
            Patch(AccessTools.DeclaredMethod(typeof(Map), nameof(Map.MapPostTick)), prefix: nameof(NotNow));
            Patch(AccessTools.DeclaredMethod(typeof(Storyteller), nameof(Storyteller.StorytellerTick)), prefix: nameof(NotNow));
        }
        else
        {
            Patch(AccessTools.DeclaredMethod(typeof(Thing), nameof(Thing.DoTick)), prefix: nameof(NoPawn));
            Patch(AccessTools.DeclaredMethod(typeof(StoryState), nameof(StoryState.Notify_IncidentFired)), postfix: nameof(Fired));
            Patch(AccessTools.DeclaredMethod(typeof(QuestManager), nameof(QuestManager.Add)), postfix: nameof(NewQuest));
            Patch(AccessTools.DeclaredMethod(typeof(LetterStack), nameof(LetterStack.ReceiveLetter), new[] { typeof(Letter), typeof(string), typeof(int), typeof(bool) }), postfix: nameof(Told));
        }
        AutoTest.OnBegin.Add(Begin);
        AutoTest.Hourly.Add(Hour);
        AutoTest.Checks.Add(End);
    }

    private static bool NotNow() => !running;
    private static bool NoPawn(Thing __instance) => !running || __instance is not Pawn;
    private static bool KeepColonistAlive(Pawn __instance) => !(__instance.Faction == Faction.OfPlayer && __instance.RaceProps.Humanlike);

    private static void Recorded(ChronicleEntry __result)
    {
        if (__result?.def == null || !SimClock.InHistory && !running) return;
        int when = SimClock.InHistory ? __result.ticksAbs / GenDate.TicksPerYear : year;
        SortedDictionary<int, SortedDictionary<string, int>> of = SimClock.InHistory ? past : live;
        if (!of.TryGetValue(when, out var counts)) of[when] = counts = new SortedDictionary<string, int>(StringComparer.Ordinal);
        counts[__result.def.defName] = counts.GetValueOrDefault(__result.def.defName) + 1;
    }

    private static void TownDay(CompSettlementLife s)
    {
        ref Towns t = ref towns;
        t.days++;
        if (s.famineDays > 0) t.hungry++;
        if (s.famineAnnounced) t.famine++;
        CommodityDef food = LWDefOf.LW_Food;
        t.full += s.population / Math.Max(1f, s.populationCapacity);
        t.stores += Math.Min(1f, s.Stock(food) / Math.Max(1f, s.TargetStock(food)));
        t.imports += (s.importsDaily is { } i && food.index < i.Length ? i[food.index] : 0f) / Math.Max(0.01f, s.consumptionPerCapita[food.index] * s.population);
        t.prosperity += s.prosperity;
        t.people += s.population;
    }

    private static string Describe(Towns t)
    {
        double n = Math.Max(1, t.days);
        return $"towndays={t.days} hungry={F(100 * t.hungry / n)}% famine={F(100 * t.famine / n)}% full={F(t.full / n)} stores={F(t.stores / n)} imports={F(100 * t.imports / n)}% prosperity={F(t.prosperity / n)} people={F(t.people / n)}";
    }

    private static void Begin()
    {
        begin = Find.TickManager.TicksGame;
        townsPast = towns;
        towns = default;
        LivingWorldComponent comp = LivingWorldComponent.Instance;
        foreach (War w in comp.wars)
            if (w.ended) warsOver.Add(w.id);
        running = true;
        Report($"setup arm={Arm} seed={Seed} days={AutoTest.Days} storyteller={Find.Storyteller.def.defName} history={WorldHistory.LastYearsUsed} towns={comp.activeSettlements.Count} peoples={comp.factionStates.Count(Lives)} twelfth={GenLocalDate.Twelfth(Find.AnyPlayerHomeMap)}");
        if (World)
        {
            int last = past.Count == 0 ? 0 : past.Keys.Max();
            // The first years of the past seed the world: its last thirty are what a player reads.
            foreach (string kind in Kinds(past)) Report($"past {kind} all={Per(past, kind, int.MinValue, last)} last30={Per(past, kind, last - 29, last)} kept={comp.chronicle.entries.Count(e => e.def.defName == kind)} years={past.Count}");
            Report($"past towns {Describe(townsPast)}");
            Aims(comp, "landing");
            return;
        }
        Map home = Find.AnyPlayerHomeMap;
        foreach (Faction f in Find.FactionManager.AllFactionsListForReading.Where(f => !f.IsPlayer && !f.Hidden && !f.defeated))
        {
            var near = Find.WorldObjects.Settlements.Where(s => s.Faction == f && s.Tile.Layer == home.Tile.Layer).Select(s => (s, d: Find.WorldGrid.ApproxDistanceInTiles(s.Tile, home.Tile))).OrderBy(x => x.d).Take(5);
            Report($"people {f.loadID} def={f.def.defName} name={Word(f.Name)} relation={f.PlayerRelationKind} towns={string.Join(",", near.Select(x => $"{Word(x.s.Label)}@{x.d:F0}"))}");
        }
    }

    private static bool Lives(FactionState fs) => fs.faction is { defeated: false } && fs.settlements.Count > 0;

    /// <summary>How many rulers mean to conquer or avenge themselves on the same people, the most first.</summary>
    private static void Aims(LivingWorldComponent comp, string when)
    {
        var aims = comp.factionStates.Where(fs => Lives(fs) && fs.goal is RulerGoalKind.Conquer or RulerGoalKind.Avenge && fs.goalTargetId >= 0)
            .GroupBy(fs => fs.goalTargetId).Select(g => (g.Key, conquer: g.Count(fs => fs.goal == RulerGoalKind.Conquer), avenge: g.Count(fs => fs.goal == RulerGoalKind.Avenge)))
            .OrderByDescending(x => x.conquer + x.avenge).ThenBy(x => x.Key).ToList();
        // Of the conquerors who share the first target: how many have another people weak enough to go for.
        int choice = aims.Count == 0 ? 0 : comp.factionStates.Count(fs => Lives(fs) && fs.goal == RulerGoalKind.Conquer && fs.goalTargetId == aims[0].Key
            && comp.factionStates.Any(o => o != fs && Lives(o) && o.factionId != aims[0].Key && fs.faction.HostileTo(o.faction) && (fs.strength + 1f) / (o.strength + 1f) > 1.2f));
        Report($"aims {when} rulers={aims.Sum(x => x.conquer + x.avenge)} targets={aims.Count} most={string.Join(",", aims.Take(5).Select(x => $"{x.Key}:{x.conquer}+{x.avenge}"))} choice={choice}");
    }

    private static void Hour()
    {
        if (!running) return;
        int now = Find.TickManager.TicksGame, day = (now - begin) / GenDate.TicksPerDay;
        foreach (Map map in Find.Maps.Where(m => m.IsPlayerHome).ToList()) SendOff(map, day);
        if (day == lastDay) return;
        lastDay = day;
        LivingWorldComponent comp = LivingWorldComponent.Instance;
        foreach (War w in comp.wars)
            if (w.ended && warsOver.Add(w.id) && w.battles == 0 && w.endTicks - (long)w.startTicks >= Tuning.T.warStalemateDays * (long)GenDate.TicksPerDay) stale.Add($"{day}:{w.factionA}-{w.factionB}");
        if (World && day / GenDate.DaysPerYear > year) CloseYear(comp);
    }

    private static void CloseYear(LivingWorldComponent comp)
    {
        Report($"live year={year + 1} towns {comp.activeSettlements.Count} {Describe(towns)}");
        towns = default;
        Aims(comp, $"year{year + 1}");
        year++;
    }

    /// <summary>Counts every group that came since the last look, and lets it go home.</summary>
    private static void SendOff(Map map, int day)
    {
        foreach (Lord lord in map.lordManager.lords.ToList())
        {
            if (lord.faction == null || lord.faction.IsPlayer || !lords.Add(lord.loadID)) continue;
            string kind = lord.LordJob is LordJob_TradeWithColony ? "traders" : lord.LordJob is LordJob_VisitColony ? "visitors" : lord.faction.HostileTo(Faction.OfPlayer) ? "raid" : lord.LordJob.GetType().Name;
            List<Pawn> people = lord.ownedPawns.Where(p => p.RaceProps.Humanlike).ToList();
            if (people.Count == 0) continue;
            landed[kind] = landed.GetValueOrDefault(kind) + 1;
            Report($"landed day={day} {kind} faction={lord.faction.loadID} def={lord.faction.def.defName} people={people.Count} recruitable={people.Count(p => p.guest?.Recruitable == true)} addicted={people.Count(Addicted)} kin={string.Join(",", people.GroupBy(p => p.genes?.Xenotype?.defName ?? "none").Select(g => $"{g.Key}:{g.Count()}"))}");
        }
        foreach (Pawn p in map.mapPawns.AllPawnsSpawned.Where(p => p.Faction is { IsPlayer: false } && !p.IsPrisonerOfColony).ToList()) p.ExitMap(allowedToJoinOrCreateCaravan: false, Rot4.Random);
    }

    private static bool Addicted(Pawn p) => p.health.hediffSet.hediffs.Any(h => h is Hediff_Addiction);

    private static void Fired(FiringIncident fi)
    {
        if (!running || fi?.def == null) return;
        incidents[fi.def.defName] = incidents.GetValueOrDefault(fi.def.defName) + 1;
        if (fi.def != IncidentDefOf.RaidEnemy && fi.def != IncidentDefOf.TraderCaravanArrival && fi.def != IncidentDefOf.VisitorGroup) return;
        WorldParty party = WorldParty.All.FirstOrDefault(p => p.deferredParms == fi.parms);
        Report($"fired day={(Find.TickManager.TicksGame - begin) / GenDate.TicksPerDay} {fi.def.defName} faction={fi.parms.faction?.loadID ?? -1} def={fi.parms.faction?.def.defName} town={(party?.Origin is { } town ? Word(town.Label) : "none")} points={fi.parms.points:F0} way={(party == null ? "direct" : "walked")}");
    }

    private static void NewQuest(Quest quest)
    {
        if (!running || quest?.root == null) return;
        quests[quest.root.defName] = quests.GetValueOrDefault(quest.root.defName) + 1;
    }

    private static void Told(Letter let)
    {
        if (!running || let == null) return;
        Report($"letter day={(Find.TickManager.TicksGame - begin) / GenDate.TicksPerDay} kind={let.def?.defName} faction={let.relatedFaction?.loadID ?? -1} {(let.relatedFaction == null ? "none" : let.relatedFaction.PlayerRelationKind.ToString())} label={Word(let.Label.Resolve())}");
    }

    private static IEnumerable<string> End()
    {
        LivingWorldComponent comp = LivingWorldComponent.Instance;
        if (World)
        {
            if (towns.days > 0 && lastDay >= (year + 1) * GenDate.DaysPerYear - 2) CloseYear(comp);
            int last = past.Count == 0 ? 0 : past.Keys.Max();
            float years = Math.Max(1, AutoTest.Days) / (float)GenDate.DaysPerYear;
            foreach (string kind in Kinds(past).Union(Kinds(live)).OrderBy(k => k, StringComparer.Ordinal))
                Report($"rate {kind} past={Per(past, kind, last - 29, last)} live={F(live.Values.Sum(y => y.GetValueOrDefault(kind)) / years)} byyear={string.Join(",", live.Select(y => y.Value.GetValueOrDefault(kind)))}");
            Report($"stalepeace count={stale.Count} {string.Join(" ", stale)}");
        }
        Report($"summary arm={Arm} seed={Seed} storyteller={Find.Storyteller.def.defName} days={AutoTest.Days} landed={List(landed)} incidents={List(incidents)} quests={List(quests)} parties={WorldParty.All.Count}");
        yield break;
    }

    private static IEnumerable<string> Kinds(SortedDictionary<int, SortedDictionary<string, int>> of) => of.Values.SelectMany(y => y.Keys).Distinct().OrderBy(k => k, StringComparer.Ordinal);

    private static string Per(SortedDictionary<int, SortedDictionary<string, int>> of, string kind, int from, int to)
    {
        var years = of.Where(y => y.Key >= from && y.Key <= to).ToList();
        return F(years.Sum(y => y.Value.GetValueOrDefault(kind)) / (double)Math.Max(1, years.Count));
    }

    private static string List(SortedDictionary<string, int> counts) => counts.Count == 0 ? "none" : string.Join(",", counts.Select(c => $"{c.Key}:{c.Value}"));
    private static string Seed => Environment.GetEnvironmentVariable("LIVINGWORLD_SEED") is { Length: > 0 } seed ? seed : "livingworld";
    private static string Word(string text) => text.NullOrEmpty() ? "?" : text.StripTags().Replace(' ', '_').Replace('\n', '_');
    private static string F(double value) => FormattableString.Invariant($"{value:F2}");

    private static void Report(string line)
    {
        Log.ResetMessageCount(); // the chronicle of a whole past is in the same log
        Log.Message(Tag + line);
    }
}
