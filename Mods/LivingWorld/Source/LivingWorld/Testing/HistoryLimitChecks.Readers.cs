using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using Verse;

namespace LivingWorld.Testing;

internal static partial class HistoryLimitChecks
{
    private const int Now = 47 * GenDate.TicksPerYear, Old = -550 * GenDate.TicksPerYear;
    private const string Marker = "HL4 visitor report";
    private static int dispatches, reports;
    private static FactionState left, right;

    private static bool Peace(FactionState from, FactionState to, EnvoyMission mission)
    {
        if (mission != EnvoyMission.Peace || !(from == left && to == right || from == right && to == left)) return true;
        dispatches++;
        return false;
    }

    private static bool Message(string text)
    {
        if (!text.Contains(Marker)) return true;
        reports++;
        return false;
    }

    private static void Readers(LivingWorldComponent c)
    {
        var before = (c.chronicle, c.legends, c.nextLegendId, Claims.StatGoals, LivingWorldMod.Stored.letterPolicy, c.wars);
        var id = Traverse.Create(c).Field("nextId");
        int next = id.GetValue<int>();
        var hooks = new Harmony("urekd.livingworld.test.readers");
        Rand.PushState(47);
        try
        {
            c.chronicle = new();
            c.legends = new();
            LivingWorldMod.Stored.letterPolicy = LetterPolicy.Off;
            var sides = c.livingStates.Where(f => f.faction is { defeated: false, IsPlayer: false, leader.Dead: false } &&
                f.settlements.Any(t => t.Active && t.Settlement.Faction == f.faction)).Take(2).ToArray();
            if (sides.Length != 2) throw new InvalidOperationException("HL4 requires two living NPC sides");
            (left, right) = (sides[0], sides[1]);
            hooks.Patch(AccessTools.Method(typeof(Envoys), nameof(Envoys.Send)),
                prefix: new HarmonyMethod(typeof(HistoryLimitChecks), nameof(Peace)));
            hooks.Patch(AccessTools.Method(typeof(Messages), nameof(Messages.Message),
                new[] { typeof(string), typeof(LookTargets), typeof(MessageTypeDef), typeof(bool) }),
                prefix: new HarmonyMethod(typeof(HistoryLimitChecks), nameof(Message)));
            War Pair(int stamp) => new() { startTicks = stamp, factionA = left.factionId, factionB = right.factionId,
                nameA = left.Name, nameB = right.Name };
            string day = GenDate.TicksPerDay.ToStringTicksToPeriod(allowSeconds: false, shortForm: true);
            foreach (var (stamp, end, wanted) in new (int, int?, string)[]
            {
                (Old, null, "597 years"), (Old, Now, "597 years"),
                (Now - GenDate.TicksPerDay, null, day), (Now - GenDate.TicksPerDay, Now, day),
                (Now - 4 * GenDate.TicksPerDay, Now - 3 * GenDate.TicksPerDay, day)
            })
            {
                var war = Pair(stamp);
                war.ended = end.HasValue;
                war.endTicks = end ?? 0;
                c.wars = new() { war };
                string panel = (string)AccessTools.Method(typeof(Page_Wars), "WarMetadata").Invoke(null, new object[] { war, WarTitles.TitlesFor(c) });
                var lines = LegendsExport.Build(c).sections.Single(s => s.id == "wars").blocks.Last().lines;
                Expect(panel.Contains(wanted), $"HL4 panel start={stamp} end={end} expected {wanted}: {panel}");
                Expect(lines.Any(line => line.Contains(wanted)), $"HL4 export start={stamp} end={end} expected {wanted}: {string.Join("/", lines)}");
            }
            foreach (int stamp in new[] { Now - 1, Old, FactionState.Never })
            {
                c.legends.Clear();
                Diplomacy.EndWar(Pair(stamp), null);
                long duration = ((long)Now - stamp) / GenDate.TicksPerYear;
                Expect(duration == 0 ? c.legends.Count == 0 : c.legends.Count == 1 && c.legends[0].detail == $"years:{duration}",
                    $"HL4 EndWar stamp={stamp} years={duration}");
            }
            var consider = AccessTools.Method(typeof(Diplomacy), "ConsiderPeace",
                new[] { typeof(LivingWorldComponent), typeof(War), typeof(FactionState), typeof(FactionState), typeof(float) })
                ?? throw new MissingMethodException("Diplomacy.ConsiderPeace");
            foreach (bool ancient in new[] { false, true })
            foreach (int stamp in new[] { Now - 9 * 60000, Now - 12 * 60000, Old })
            {
                var war = Pair(stamp);
                war.ancient = ancient;
                c.wars = new() { war };
                dispatches = 0;
                Rand.PushState(19);
                try { consider.Invoke(null, new object[] { c, war, left, right, 1000f }); }
                finally { Rand.PopState(); }
                int due = stamp == Old || !ancient && stamp == Now - 12 * 60000 ? 1 : 0;
                Expect(dispatches == due, $"HL4 ConsiderPeace ancient={ancient} stamp={stamp} calls={dispatches} wanted {due}");
            }
            var cache = Traverse.Create(typeof(Diplomacy)).Field("nearestCache").GetValue<Dictionary<long, (float dist, int tick)>>();
            long key = Diplomacy.Key(left.factionId, right.factionId);
            bool had = cache.TryGetValue(key, out var saved);
            try
            {
                var nearest = AccessTools.Method(typeof(Diplomacy), "NearestDistance");
                foreach (int stamp in new[] { Now - 1, Old })
                {
                    cache[key] = (-123f, stamp);
                    float got = (float)nearest.Invoke(null, new object[] { left, right });
                    Expect(stamp == Old ? got >= 0 && cache[key].tick == Now : got == -123f, $"HL4 nearest at {stamp}");
                }
            }
            finally { if (had) cache[key] = saved; else cache.Remove(key); }
            foreach (var goal in new[] { RulerGoalKind.Hold, RulerGoalKind.Expand })
            foreach (int stamp in new[] { Now - 1, Old })
            {
                var state = new FactionState { faction = left.faction, factionId = left.factionId, goal = goal, goalSince = stamp };
                state.settlements.AddRange(left.settlements);
                Rulers.DailyCheck(c, state);
                Expect(state.goalSince == (stamp == Old ? Now : stamp), $"HL4 goal {goal} stamp={stamp}");
            }
            NewsAndOccupation(c, left.settlements.First(t => t.Active && t.Settlement.Faction == left.faction));
        }
        finally
        {
            hooks.UnpatchAll(hooks.Id);
            left = right = null;
            (c.chronicle, c.legends, c.nextLegendId, Claims.StatGoals, LivingWorldMod.Stored.letterPolicy, c.wars) = before;
            id.SetValue(next);
            Rand.PopState();
        }
    }

    private static void NewsAndOccupation(LivingWorldComponent c, CompSettlementLife town)
    {
        var home = town.Settlement;
        var pawn = Find.CurrentMap.mapPawns.FreeColonistsSpawned.First();
        var context = new IncidentContext { originId = home.ID, kind = ContextKind.Visit };
        var relevant = AccessTools.Method(typeof(InteractionWorker_WorldTalk), "Relevant");
        var saved = town.captiveNews;
        try
        {
            town.captiveNews = CaptiveNews.None;
            c.chronicle.entries.Clear();
            var fallback = VisitorStories.StoryOf(c, home);
            Expect(fallback != HomeStory.Sacked && !context.Fights, "HL4 news control");
            foreach (int limit in new[] { 15, 10, 20 })
            foreach (long age in new[] { limit * 60000L, limit * 60000L + 1, 2149200000L })
            {
                bool recent = age == limit * 60000L;
                c.chronicle.entries = new() { new ChronicleEntry { defName = "LW_SettlementPlundered", text = Marker,
                    ticksAbs = checked((int)(SimClock.TicksAbs - age)), tile = home.Tile, worldObjectId = home.ID, factionA = home.Faction.loadID } };
                if (limit == 15) Expect(VisitorStories.StoryOf(c, home) == (recent ? HomeStory.Sacked : fallback), $"HL4 StoryOf age={age}");
                if (limit == 10) Expect((bool)relevant.Invoke(null, new object[] { c, TalkTopic.War, pawn }) == recent, $"HL4 WorldTalk age={age}");
                if (limit == 20)
                {
                    reports = 0;
                    PlayerDeeds.TellNews(context);
                    Expect(reports == (recent ? 1 : 0), $"HL4 TellNews age={age} reports={reports}");
                }
            }
        }
        finally { town.captiveNews = saved; }

        foreach (int stamp in new[] { Now - 1, Now - 3 * GenDate.TicksPerYear, Old })
        {
            // Retain the real settlement and immutable profile, isolate all daily writes.
            var s = (CompSettlementLife)AccessTools.Method(typeof(object), "MemberwiseClone").Invoke(town, null);
            s.stock = Enumerable.Repeat(100000f, Commodities.Count).ToArray();
            s.producedDaily = s.importsDaily = null;
            s.faithKeys = null;
            s.originalFactionId = right.factionId;
            s.occupiedSinceTicks = stamp;
            s.prosperity = .5f;
            s.unrest = .2f;
            SettlementEconomy.DailyStep(s, null, 1f, false);
            Expect(s.Occupied && s.hunger == 0 && Faiths.UnrestTerm(s) == 0 && Tributaries.UnrestTerm(s) == 0 && Expansion.Overstretch(null) == 0 &&
                SettlementEconomy.UnrestTarget(0, false, s.prosperity, .45f, 0) > .22f &&
                SettlementEconomy.UnrestTarget(0, false, s.prosperity, 0, 0) < .18f, "HL4 occupation control");
            Expect(Math.Abs(s.unrest - (stamp == Now - 1 ? .22f : .18f)) < .0001f, $"HL4 occupation at {stamp} unrest={s.unrest}");
        }
    }
}
