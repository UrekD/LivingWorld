using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using Verse;

namespace LivingWorld.Testing;

/// <summary>
/// Plan threats-census (specs/town-threats.md, slice 1a): how many towns are attacked in years of the live game, near the colony and far from it, how it ends and how many people
/// a faction loses by it. The settings are the ones a player gets; only the colony is spared (no threats of its own, nobody of it dies, hungers or is hunted), so that it is there for ten years.
/// It watches and judges nothing: the goals are for the mean of three worlds, which tools/threats-census.sh plays and adds up (LIVINGWORLD_SEED, and
/// LIVINGWORLD_THREATS_WORLD=big for a full planet). The letters are those the colony gets with the goodwill of its own making and nothing followed; a letter could be answered
/// when a caravan that leaves at once arrives before the fight ends (<see cref="CaravanEta"/>). A colony that nobody plays makes hardly a friend, so the same is counted for every
/// threat near it, as if each of those towns were a friend's: the most a player could be told.
/// </summary>
internal static class ThreatCensus
{
    private const string Tag = "[LivingWorld:threats-census] ";
    private static readonly TownThreatKind[] Kinds = { TownThreatKind.Manhunters, TownThreatKind.Insects, TownThreatKind.Mechanoids };
    private static readonly string[] Ends = { "won", "lost", "attacked", "dropped" };
    /// <summary>Letters, threats told in one line, the most letters of one day, and the letters a caravan could have answered in time; then the last two for every threat near the colony.</summary>
    private static readonly string[] News = { "letters", "lines", "lettersaday", "intime", "nearaday", "nearintime" };

    private static int lettersDay = -1, lettersToday, nearDay = -1, nearToday, begin, lastDay = -1, exposedDays, daysOfYear, nearTowns, nearFree, nearTownsYear, nearFreeYear, townsStart;
    /// <summary>Of the whole run and of this year: near.Manhunters, far.Insects, won, refused.near.cap ...</summary>
    private static readonly SortedDictionary<string, int> total = new SortedDictionary<string, int>(StringComparer.Ordinal), ofYear = new SortedDictionary<string, int>(StringComparer.Ordinal);
    private static readonly HashSet<int> seen = new HashSet<int>();
    private static Account account;
    private static (float share, string where) worst = (0f, "none");
    private static readonly List<string> problems = new List<string>();

    /// <summary>The people every faction lost to threats, year by year: each loss when it happens, to whoever owns the town at that moment.</summary>
    internal sealed class Account
    {
        private readonly int begin;
        private readonly Action closing;
        /// <summary>By faction id: its people when the year began, and those it lost to threats since.</summary>
        internal readonly Dictionary<int, float> people = new Dictionary<int, float>(), lost = new Dictionary<int, float>();
        /// <summary>By faction id: its towns when the year began.</summary>
        internal readonly Dictionary<int, int> towns = new Dictionary<int, int>();
        internal int year;

        /// <summary><paramref name="closing"/> is called at the end of a year, with its losses still in <see cref="lost"/>.</summary>
        internal Account(int begin, Action closing)
        {
            (this.begin, this.closing) = (begin, closing);
            Open();
        }

        private void Open()
        {
            lost.Clear();
            people.Clear();
            towns.Clear();
            foreach (CompSettlementLife s in LivingWorldComponent.Instance.activeSettlements)
            {
                int id = s.Settlement.Faction.loadID;
                people[id] = people.GetValueOrDefault(id) + s.population;
                towns[id] = towns.GetValueOrDefault(id) + 1;
            }
        }

        internal bool Turn(int now)
        {
            bool turned = false;
            for (; now - begin >= (year + 1) * GenDate.TicksPerYear; turned = true)
            {
                closing();
                year++;
                Open();
            }
            return turned;
        }

        internal void Lost(CompSettlementLife life, float loss, int now)
        {
            bool turned = Turn(now); // the hour of the loss may be the first of a year, and is told here before anywhere else
            if (life.Settlement.Faction is not { } f) return;
            if (!people.TryGetValue(f.loadID, out float had)) (people[f.loadID], towns[f.loadID]) = (PeopleOf(f) + loss, TownsOf(f).Count()); // new since the year began
            else if (turned) people[f.loadID] = had + loss; // counted without those just lost
            lost[f.loadID] = lost.GetValueOrDefault(f.loadID) + loss;
        }

        /// <summary>The largest share of its people that a faction of two or more towns lost this year. One lost fight takes more than the goal from a faction of one town, so those do not count.</summary>
        internal (float share, string where) Most()
        {
            (float share, string where) most = (0f, "none");
            foreach (var (id, dead) in lost)
            {
                if (towns[id] < 2) continue;
                float share = dead / Math.Max(1f, people[id]);
                if (share > most.share) most = (share, $"year{year + 1}:faction{id}:people{people[id]:F0}");
            }
            return most;
        }
    }

    internal static void Register()
    {
        // Patched here and not by an attribute: no other plan and no player has these two.
        var harmony = new Harmony(LivingWorldStartup.HarmonyId + ".threatcensus");
        harmony.Patch(AccessTools.DeclaredMethod(typeof(Pawn), nameof(Pawn.Kill)), prefix: new HarmonyMethod(AccessTools.DeclaredMethod(typeof(ThreatCensus), nameof(KeepColonistAlive))));
        harmony.Patch(AccessTools.DeclaredMethod(typeof(IncidentWorker), nameof(IncidentWorker.TryExecute)),
            prefix: new HarmonyMethod(AccessTools.DeclaredMethod(typeof(ThreatCensus), nameof(SpareColony))) { priority = Priority.First });
        AutoTest.OnBegin.Add(Begin);
        AutoTest.Hourly.Add(Hour);
        AutoTest.AfterReload.Add(Watch);
        AutoTest.DailyMetrics.Add(TownThreats.MetricsLine);
        AutoTest.Checks.Add(End);
    }

    private static bool KeepColonistAlive(Pawn __instance) => !(__instance.Faction == Faction.OfPlayer && __instance.RaceProps.Humanlike);

    private static bool SpareColony(IncidentWorker __instance, ref bool __result)
    {
        if (__instance.def?.category != IncidentCategoryDefOf.ThreatBig && __instance.def?.category != IncidentCategoryDefOf.ThreatSmall) return true;
        return __result = false;
    }

    /// <summary>Refuses a setup in which nothing can happen (what is thrown here ends the run as failed).</summary>
    private static void Begin()
    {
        if (!TownThreats.Enabled) throw new InvalidOperationException("threats-census: threats to towns are off in the settings");
        if (!Find.Storyteller.difficulty.allowBigThreats) throw new InvalidOperationException("threats-census: the difficulty has no big threats, so no town is attacked");
        // A colonist who cannot die is hunted for ever: from the first hunt on a day took up to 130 seconds instead of 8 (29 Dec), too slow for ten years in a night.
        Find.Storyteller.difficulty.predatorsHuntHumanlikes = false;
        begin = Find.TickManager.TicksGame;
        townsStart = LivingWorldComponent.Instance.activeSettlements.Count;
        account = new Account(begin, CloseYear);
        Watch();
        Report($"setup seed={Seed} days={AutoTest.Days} towns={townsStart} near={Near().Count()} difficulty={Find.Storyteller.difficultyDef?.defName}");
    }

    /// <summary>The hooks are cleared with every new component, so they are set again after the reload.</summary>
    private static void Watch()
    {
        TownThreats.TestEnded = (_, _, why) => Count(why is "won" or "lost" or "attacked" ? why : "dropped");
        TownThreats.TestPeopleLost = account.Lost;
        ThreatNews.TestSign = Told;
        TownThreats.TestRefused = (near, why) => Count($"refused.{(near ? "near" : "far")}.{why.Replace(' ', '-')}");
    }

    private static void Told(TownThreat r, CompSettlementLife life, bool letter)
    {
        Count(letter ? "letters" : "lines");
        if (!letter) return;
        CountOfDay(ref lettersDay, ref lettersToday, GenDate.DaysPassed, "lettersaday");
        if (InTime(r, life)) Count("intime");
    }

    private static void CountOfDay(ref int dayBefore, ref int today, int day, string most)
    {
        today = day == dayBefore ? today + 1 : 1;
        dayBefore = day;
        foreach (SortedDictionary<string, int> counts in new[] { total, ofYear }) counts[most] = Math.Max(counts.GetValueOrDefault(most), today);
    }

    private static bool InTime(TownThreat r, CompSettlementLife life) =>
        CaravanEta.FromHome(life.Settlement.Tile) is { Valid: true, reachable: true } e && CaravanEta.InTime(e.ticks, r.endTick - r.startTick);

    private static string Seed => Environment.GetEnvironmentVariable("LIVINGWORLD_SEED") is { Length: > 0 } seed ? seed.Replace(' ', '_') : "livingworld";

    private static IEnumerable<CompSettlementLife> Near() => LivingWorldComponent.Instance.activeSettlements.Where(s => s.Active && TownThreats.NearColony(s.Settlement.Tile));

    /// <summary>Counts the threats that started since the last look. None is over within an hour.</summary>
    private static void Look()
    {
        if (LivingWorldComponent.Instance.lw_townThreats is not { } list) return;
        foreach (TownThreat r in list)
        {
            if (!seen.Add(r.id) || TownThreats.Town(r.townId) is not { } life) continue;
            bool near = TownThreats.NearColony(life.Settlement.Tile);
            Count($"{(near ? "near" : "far")}.{r.kind}");
            if (!near) continue;
            CountOfDay(ref nearDay, ref nearToday, r.startTick / GenDate.TicksPerDay, "nearaday");
            if (InTime(r, life)) Count("nearintime");
        }
    }

    /// <summary>Nobody manages the colony: its people are fed and steady as in the plan life, and one who would be dead by now, or lies there, is well again.</summary>
    private static void KeepColonyWell()
    {
        foreach (Pawn p in PawnsFinder.AllMaps_FreeColonistsSpawned.ToList())
        {
            if (p.needs?.food != null) p.needs.food.CurLevelPercentage = 1f;
            if (p.needs?.mood != null) p.needs.mood.CurLevel = Math.Max(p.needs.mood.CurLevel, 0.7f);
            if (p.Downed || p.health.ShouldBeDead()) p.health.RemoveAllHediffs();
        }
    }

    private static void Hour()
    {
        LivingWorldComponent comp = LivingWorldComponent.Instance;
        KeepColonyWell();
        Look();
        int now = Find.TickManager.TicksGame, day = now / GenDate.TicksPerDay;
        account.Turn(now);
        if (day == lastDay) return;
        lastDay = day;
        if (comp.threatClockStartTick < 0 || now - comp.threatClockStartTick < Tuning.T.threatFreeDays * GenDate.TicksPerDay) return;
        exposedDays++;
        daysOfYear++;
        HashSet<int> marched = TownThreats.MarchedOn();
        int near = 0, free = 0;
        foreach (CompSettlementLife s in Near())
        {
            near++;
            if (TownThreats.BlockedWhy(comp, s, now, marched) == null && Kinds.Any(TownThreats.GateOpen)) free++;
        }
        (nearTowns, nearTownsYear, nearFree, nearFreeYear) = (nearTowns + near, nearTownsYear + near, nearFree + free, nearFreeYear + free);
    }

    private static IEnumerable<CompSettlementLife> TownsOf(Faction f) => LivingWorldComponent.Instance.activeSettlements.Where(s => s.Settlement.Faction == f);
    private static float PeopleOf(Faction f) => TownsOf(f).Sum(s => s.population);

    private static void CloseYear()
    {
        (float share, string where) most = account.Most();
        if (most.share > worst.share) worst = most;
        Report($"year={account.year + 1} days={daysOfYear} {Figures(ofYear, daysOfYear, nearTownsYear, nearFreeYear)} mostlost={Percent(most.share)} mostlostby={most.where}");
        ofYear.Clear();
        (daysOfYear, nearTownsYear, nearFreeYear) = (0, 0, 0);
    }

    private static string Figures(SortedDictionary<string, int> counts, int days, int near, int free)
    {
        var line = new List<string>();
        foreach (string where in new[] { "near", "far" })
        {
            line.Add($"{where}={Kinds.Sum(k => counts.GetValueOrDefault($"{where}.{k}"))}");
            foreach (TownThreatKind k in Kinds) line.Add($"{where}.{k}={counts.GetValueOrDefault($"{where}.{k}")}");
        }
        foreach (string end in Ends) line.Add($"{end}={counts.GetValueOrDefault(end)}");
        foreach (string news in News) line.Add($"{news}={counts.GetValueOrDefault(news)}");
        line.Add($"neartowns={F(near / (float)Math.Max(1, days))}");
        line.Add($"nearfree={F(free / (float)Math.Max(1, days))}");
        string refused = string.Join(",", counts.Where(c => c.Key.StartsWith("refused.")).Select(c => $"{c.Key.Substring(8)}:{c.Value}"));
        line.Add($"refused={(refused.Length == 0 ? "none" : refused)}");
        return string.Join(" ", line);
    }

    private static IEnumerable<string> End()
    {
        Look();
        CloseYear();
        // Days are those after the free days: rates per year are counted from them.
        Report($"summary seed={Seed} towns={townsStart} days={exposedDays} {Figures(total, exposedDays, nearTowns, nearFree)} mostlost={Percent(worst.share)} mostlostby={worst.where}");
        int started = Kinds.Sum(k => total.GetValueOrDefault("near." + k) + total.GetValueOrDefault("far." + k));
        int ended = Ends.Sum(e => total.GetValueOrDefault(e)), open = LivingWorldComponent.Instance.lw_townThreats?.Count ?? 0;
        if (started != ended + open) problems.Add($"threats-census: {started} threats started, {ended} ended and {open} are open");
        if (started != TownThreats.StatStarted) problems.Add($"threats-census: {started} threats were seen, {TownThreats.StatStarted} started");
        if (total.GetValueOrDefault("lettersaday") > 1) problems.Add($"threats-census: {total["lettersaday"]} letters about threats on one day");
        return problems;
    }

    private static void Count(string what)
    {
        total[what] = total.GetValueOrDefault(what) + 1;
        ofYear[what] = ofYear.GetValueOrDefault(what) + 1;
    }

    /// <summary>In full, not rounded: 5.003 % is over a limit of 5 %.</summary>
    internal static string Percent(float share) => FormattableString.Invariant($"{share * 100.0:G9}");
    private static string F(float value) => FormattableString.Invariant($"{value:F2}");
    private static void Report(string line) => Log.Message($"{Tag}tick={Find.TickManager.TicksGame} {line}");
}
