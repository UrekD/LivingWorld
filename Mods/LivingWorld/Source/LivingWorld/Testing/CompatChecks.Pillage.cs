using System;
using System.Collections.Generic;
using System.Linq;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Verse;
using Verse.AI.Group;

namespace LivingWorld.Testing
{
    public static partial class CompatChecks
    {
        private static void PillageCases(List<(string group, string name, Func<string> body)> cases)
        {
            cases.Add(("everywhere", "pi1", PillageMembers));
            cases.Add(("pillage", "pi2", () => WithClan(PillageMarch)));
            cases.Add(("pillage", "pi3", () => WithClan(PillageCutOff)));
            cases.Add(("pillage", "pi4", () => WithClan(PillageAtOnce)));
            cases.Add(("pillage", "pi5", () => WithClan(PillageOther)));
            cases.Add(("everywhere", "pi6", () => ChangedOnTheWay("pi6", PillageCompat.RaidName)));
            cases.Add(("everywhere", "pi7", () => GoneOnTheWay("pi7", PillageCompat.RaidName)));
            cases.Add(("pillage", "pi8", () => WithClan(PillageTruce)));
            cases.Add(("pillage", "pi9", () => WithClan((map, clan, def) => RaidAgain("pi9", map, clan, def))));
            cases.Add(("pillage", "pi10", () => WithClan(PillageWarlord, leadership: true)));
        }

        private static string PillageMembers()
        {
            WChk("pi1", PillageCompat.Active == DwActive(PillageCompat.PackageId), "the pillage adapter and the active mod list disagree");
            foreach (Type t in new[] { null, typeof(MfmRaidOther), typeof(MfmRaid), typeof(MfmRaidWayIn) })
                WChk("pi1", PillageCompat.Resolve(t, out _, out _, out _) == null, $"accepted an incomplete worker {t}");
            return null;
        }

        private static string WithClan(Action<Map, Faction, IncidentDef> body, bool leadership = false)
        {
            Map map = Find.AnyPlayerHomeMap;
            IncidentDef def = DefDatabase<IncidentDef>.GetNamed(PillageCompat.RaidName);
            Faction clan = Find.FactionManager.AllFactionsListForReading.FirstOrDefault(f => f.def.defName == "VFEM2_ClanRough");
            if (!PillageCompat.Handles(def.Worker) || !FactionState.IsSimulated(clan) || Bridge.PickSource(clan, map.Tile, true) == null)
                throw new InvalidOperationException($"no pillage worker or reachable simulated clan town ({def.Worker.GetType()}, clan {clan?.def.defName})");
            int goodwill = clan.PlayerGoodwill;
            bool figures = LivingWorldMod.Settings.figures;
            try
            {
                if (!clan.HostileTo(Faction.OfPlayer)) clan.TryAffectGoodwillWith(Faction.OfPlayer, -100 - goodwill, false, false);
                // Only the leadership case may register a figure from a group the fixture will destroy.
                LivingWorldMod.Settings.figures = leadership;
                body(map, clan, def);
            }
            finally
            {
                LivingWorldMod.Settings.figures = figures;
                if (goodwill != clan.PlayerGoodwill) clan.TryAffectGoodwillWith(Faction.OfPlayer, goodwill - clan.PlayerGoodwill, false, false);
            }
            return null;
        }

        // GetLetterText returns a string. Verse strips the tags on conversion, before the letter is formatted.
        private static string PillageDescription(Faction clan) => "VFEM_PillageRaidDesc".Translate(clan);

        private static void PillageMarch(Map map, Faction clan, IncidentDef def)
        {
            IncidentParms parms = ModRaidParms(map, PawnsArrivalModeDefOf.EdgeDrop);
            var before = new HashSet<Letter>(Find.LetterStack.LettersListForReading);
            int lords = map.lordManager.lords.Count, pawns = map.mapPawns.AllPawnsSpawned.Count;
            float expected = StorytellerUtility.DefaultThreatPointsNow(map) * 2f;
            UnmarchedRaids.LastLine = null;
            Why.storytellerAsks = parms;
            bool ran;
            try { ran = def.Worker.TryExecute(parms); }
            finally { Why.storytellerAsks = null; }
            WorldParty band = RaidBandFor(parms);
            WChk("pi2", ran && band != null, $"no march (ran {ran}, {UnmarchedRaids.LastLine})");
            if (band == null) return;
            try
            {
                WChk("pi2", band.deferredDef == def && band.Faction == clan && parms.faction == clan && band.Origin?.Faction == clan, "wrong incident, clan or town");
                WChk("pi2", band.strength == expected && parms.points == expected && parms.raidArrivalMode == PawnsArrivalModeDefOf.EdgeWalkIn
                    && parms.raidStrategy == RaidStrategyDefOf.ImmediateAttack, $"expected {expected} on foot, got {parms.points} by {parms.raidArrivalMode}");
                WChk("pi2", map.lordManager.lords.Count == lords && map.mapPawns.AllPawnsSpawned.Count == pawns, "pillagers already at the colony");
                string label = (band.kind == LWPartyDefOf.LW_RaidingParty ? "LW_RaidingPartySpottedLabel" : "LW_WarBandSpottedLabel").Translate(clan.Name).Resolve();
                WChk("pi2", NewRaidLetters(before).Any(l => l.Label.Resolve() == label && l.Text.Resolve().Contains(band.Origin.Label)), "no sighting naming the clan's town");
                before = new HashSet<Letter>(Find.LetterStack.LettersListForReading);
                bool arrived = band.kind.Worker.ArrivedAtDestination(band);
                Lord lord = map.lordManager.lords.SingleOrDefault(l => Bridge.ContextOf(l)?.partyId == band.ID);
                WChk("pi2", arrived && lord?.LordJob.GetType().FullName == "VFEMedieval.LordJob_BurnAndStealColony"
                    && lord.ownedPawns.Count > 0 && lord.ownedPawns.All(p => p.Faction == clan), $"arrival {arrived}, lord {lord?.LordJob}, wrong clan or job");
                ChoiceLetter letter = NewRaidLetters(before).SingleOrDefault(l => l.def == LetterDefOf.ThreatBig);
                WChk("pi2", letter != null && letter.Label.Resolve().StartsWith(def.letterLabel, StringComparison.Ordinal)
                    && letter.Text.Resolve().Contains(PillageDescription(clan)), $"wrong pillage letter '{letter?.Label}' with text '{letter?.Text}'");
                WChk("pi2", letter != null && Why.Answer(letter) != null && !letter.Text.Resolve().Contains("LW_RaidUnseen".Translate().Resolve()), "missing Why? link or claims to be unseen");
                WChk("pi2", UnmarchedRaids.LastLine == null, $"reported as immediate: {UnmarchedRaids.LastLine}");
                Log.Message($"{WTag}pi2: {expected} points, {lord?.ownedPawns.Count} pillagers from {band.Origin?.Label}, {lord?.LordJob.GetType().Name}");
            }
            finally { BridgeChecks.RetireBand(map, band); }
        }

        private static void PillageImmediate(string test, Map map, Faction clan, IncidentDef def, string reason, RaidRefusal refusal, bool forced = false, bool quest = false)
        {
            IncidentParms parms = ModRaidParms(map);
            parms.forced = forced;
            if (quest) parms.questTag = "LW_TestQuest";
            string text = BridgeChecks.FireAtOnce(map, def.Worker, parms, out bool ran);
            string sentence = refusal switch
            {
                RaidRefusal.PartyCap => "LW_RaidUnseenNoRoom".Translate().Resolve(),
                RaidRefusal.NoTown => "LW_RaidUnseenNoTown".Translate(clan.NameColored.Named("FACTION")).Resolve(),
                RaidRefusal.Forced => "LW_RaidUnseen".Translate().Resolve(),
                _ => null
            };
            string line = UnmarchedRaids.LastLine;
            WChk(test, ran && parms.faction == clan && line?.Contains(reason) == true && line.Contains(def.defName), $"expected {reason}, ran {ran}, log '{line}'");
            WChk(test, text?.Contains(PillageDescription(clan)) == true &&
                (sentence != null ? text.EndsWith(sentence, StringComparison.Ordinal) : !text.Contains("LW_RaidUnseen".Translate().Resolve())), $"{reason}: wrong letter '{text}'");
        }

        private static bool PillageNoRoute(ref bool __result) => __result = false;

        private static void PillageCutOff(Map map, Faction clan, IncidentDef def)
        {
            var harmony = new Harmony("urekd.livingworld.test.pillage.route");
            try
            {
                harmony.Patch(AccessTools.Method(typeof(WorldReachability), nameof(WorldReachability.CanReach), new[] { typeof(PlanetTile), typeof(PlanetTile) }),
                    prefix: new HarmonyMethod(typeof(CompatChecks), nameof(PillageNoRoute)));
                PillageImmediate("pi3", map, clan, def, "without a way over land", RaidRefusal.NoTown);
            }
            finally { harmony.UnpatchAll(harmony.Id); }
        }

        private static void PillageAtOnce(Map map, Faction clan, IncidentDef def)
        {
            LivingWorldSettings s = LivingWorldMod.Settings;
            int cap = s.maxParties;
            bool enabled = s.raidsAsWarBands;
            var towns = LivingWorldComponent.Instance.StateFor(clan).settlements.Where(t => t.initialized).ToList();
            try
            {
                s.raidsAsWarBands = false;
                PillageImmediate("pi4", map, clan, def, "raids as war bands or parties on the world map are off", RaidRefusal.SettingOff);
                s.raidsAsWarBands = enabled;
                PillageImmediate("pi4", map, clan, def, "it belongs to a quest", RaidRefusal.Quest, quest: true);
                PillageImmediate("pi4", map, clan, def, "it was forced", RaidRefusal.Forced, forced: true);
                s.maxParties = 0;
                PillageImmediate("pi4", map, clan, def, "no room for another party", RaidRefusal.PartyCap);
                s.maxParties = cap;
                foreach (var t in towns) t.initialized = false;
                PillageImmediate("pi4", map, clan, def, "no town can send it: 0 towns", RaidRefusal.NoTown);
            }
            finally
            {
                s.raidsAsWarBands = enabled;
                s.maxParties = cap;
                foreach (var t in towns) t.initialized = true;
            }
        }

        private static void PillageOther(Map map, Faction clan, IncidentDef def)
        {
            var parms = BridgeChecks.RaidOf(map, clan, PawnsArrivalModeDefOf.EdgeWalkIn);
            var worker = new BridgeChecks.OtherModsRaid { def = def };
            string text = BridgeChecks.FireAtOnce(map, worker, parms, out bool ran);
            WChk("pi5", ran && UnmarchedRaids.LastLine?.Contains("another incident's own raid") == true && text != null, "claimed another worker with the same incident name");
        }

        private static void PillageTruce(Map map, Faction clan, IncidentDef def)
        {
            var parms = ModRaidParms(map);
            def.Worker.TryExecute(parms);
            WorldParty band = RaidBandFor(parms);
            if (band == null) throw new InvalidOperationException("no band before tribute");
            var truces = AccessTools.FieldRefAccess<LivingWorldComponent, Dictionary<int, int>>("tributeTruces")(LivingWorldComponent.Instance);
            try
            {
                truces[clan.loadID] = Find.TickManager.TicksGame + GenDate.TicksPerDay;
                WChk("pi8", !band.kind.Worker.ArrivedAtDestination(band) && band.phase == PartyPhase.Returning && band.strength == band.strengthPaid, "a band broke the truce");
                BridgeChecks.FireAtOnce(map, def.Worker, ModRaidParms(map), out bool ran);
                WChk("pi8", !ran, "a new raid broke the truce");
            }
            finally
            {
                truces.Remove(clan.loadID);
                BridgeChecks.RetireBand(map, band);
            }
        }

        // A world with just the rough clan could hide a second draw. Count actual resolver calls as well.
        private static int pillageRedraws;
        private static void ObserveRedraw(bool __runOriginal)
        {
            if (__runOriginal) pillageRedraws++;
        }

        private static void PillageThreat(ref float __result) => __result = 900f;

        private static void PillageWarlord(Map map, Faction clan, IncidentDef def)
        {
            var harmony = new Harmony("urekd.livingworld.test.pillage.points");
            var parms = ModRaidParms(map);
            try
            {
                harmony.Patch(AccessTools.Method(typeof(StorytellerUtility), nameof(StorytellerUtility.DefaultThreatPointsNow)),
                    postfix: new HarmonyMethod(typeof(CompatChecks), nameof(PillageThreat)));
                def.Worker.TryExecute(parms);
            }
            finally { harmony.UnpatchAll(harmony.Id); }
            WorldParty band = RaidBandFor(parms);
            if (band == null) throw new InvalidOperationException("no large band");
            try
            {
                pillageRedraws = 0;
                foreach (string method in new[] { "TryResolveRaidFaction", "ResolveRaidPoints" })
                    harmony.Patch(AccessTools.DeclaredMethod(def.Worker.GetType(), method), postfix: new HarmonyMethod(typeof(CompatChecks), nameof(ObserveRedraw)));
                bool arrived = band.kind.Worker.ArrivedAtDestination(band);
                WChk("pi10", pillageRedraws == 0, $"the worker redrew the clan or strength {pillageRedraws} times");
                var lord = map.lordManager.lords.SingleOrDefault(l => Bridge.ContextOf(l)?.partyId == band.ID);
                Figure leader = Figures.FindFor(band.originId, FigureRole.Warlord);
                WChk("pi10", arrived && band.strength == 1800f && leader?.factionId == clan.loadID && lord?.ownedPawns.Contains(leader.pawn) == true,
                    $"after threat fell, {lord?.ownedPawns.Count} fighters from {band.strength} points, warlord {leader?.name}");
            }
            finally
            {
                harmony.UnpatchAll(harmony.Id);
                BridgeChecks.RetireBand(map, band);
            }
        }
    }
}
