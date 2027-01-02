using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using Verse;
using Verse.AI.Group;

namespace LivingWorld.Testing
{
    /// <summary>Mercenaries For Me (Compat/MercenariesCompat.cs): a changed version is left alone (m1), its hired squad marches and arrives as that mod makes it (m2), the ways in that do not march (m3),
    /// its raid as before when nothing can march (m4), other mods' raids as before (m5), a squad of a save whose mod changed or is gone (m6, m7), who does not pay (m8), a raid that fails at first (m9), a refused raise (m10) and rentals (m11, m12).</summary>
    public static partial class CompatChecks
    {
        private const string MfmNoPayer = "no hostile people with a town that can send a squad";

        private static void MfmCases(List<(string group, string name, Func<string> body)> cases)
        {
            cases.Add(("everywhere", "m1", MfmChanged));
            cases.Add(("mfm", "m2", () => MfmMarches(capture: false)));
            cases.Add(("mfm", "m3", MfmWaysIn));
            cases.Add(("mfm", "m4", MfmAsBefore));
            cases.Add(("everywhere", "m5", MfmOthers));
            cases.Add(("everywhere", "m6", () => ChangedOnTheWay("m6", MercenariesCompat.RaidName)));
            cases.Add(("everywhere", "m7", () => GoneOnTheWay("m7", MercenariesCompat.RaidName)));
            cases.Add(("mfm", "m8", MfmWhoPays));
            cases.Add(("mfm", "m9", () => MfmWith(1, (map, payer, def) => RaidAgain("m9", map, payer, def))));
            cases.Add(("mfm", "m10", MfmRefused));
            cases.Add(("mfm", "m11", MfmGuest));
            cases.Add(("mfm", "m12", MfmHired));
        }

        private static string MfmHired()
        {
            Map map = Find.AnyPlayerHomeMap;
            Pawn fighter = map.mapPawns.FreeAdultColonistsSpawned.First(p => Abroad.CanSend(p, true) && Abroad.CanSend(p, false));
            Type type = AccessTools.TypeByName("aRandomKiwi.MFM.Comp_USFM");
            ThingComp comp = fighter.AllComps.Single(c => c.GetType() == type);
            var employed = type.GetField("isMercenary");
            var hired = type.GetField("hiredByPlayer");
            object wasEmployed = employed.GetValue(comp), wasHired = hired.GetValue(comp);
            try
            {
                employed.SetValue(comp, true);
                hired.SetValue(comp, true);
                WChk("m12", !Mercenaries.CanGo(fighter) && Mercenaries.BestFighter(map) != fighter
                    && !Abroad.CanSend(fighter, true) && !Abroad.CanSend(fighter, false), "a hire was offered as a fighter or teacher");
                employed.SetValue(comp, false);
                WChk("m12", Mercenaries.CanGo(fighter) && Abroad.CanSend(fighter, false), "permanent enlistment still blocked travel");
                hired.SetValue(comp, false);
                WChk("m12", Mercenaries.CanGo(fighter) && Abroad.CanSend(fighter, false), "an outright purchase blocked travel");
                employed.SetValue(comp, true);
                WChk("m12", Mercenaries.CanGo(fighter), "employment alone counted as hired by the player");
            }
            finally
            {
                employed.SetValue(comp, wasEmployed);
                hired.SetValue(comp, wasHired);
            }
            return null;
        }

        private static string MfmGuest()
        {
            var rent = AccessTools.Method("aRandomKiwi.MFM.Utils:canBeMercenary");
            bool Offered(Pawn p, out string why)
            {
                object[] args = { p, null };
                bool result = (bool)rent.Invoke(null, args);
                why = (string)args[1];
                return result;
            }
            Map map = Find.AnyPlayerHomeMap;
            Pawn pawn = map.mapPawns.FreeAdultColonistsSpawned.First(p => Offered(p, out _));
            IntVec3 cell = pawn.Position;
            var ward = new WardRecord { pawn = pawn, state = WardState.Staying };
            LivingWorldComponent world = LivingWorldComponent.Instance;
            (world.lw_ward ??= new()).Add(ward);
            Caravan caravan = null;
            try
            {
                string expected = "LW_Ward_NoRental".Translate().Resolve();
                WChk("m11", !Offered(pawn, out string why) && why == expected, "the heir was rentable at home or got the wrong reason: " + why);
                pawn.DeSpawn();
                caravan = CaravanMaker.MakeCaravan(new[] { pawn }, Faction.OfPlayer, map.Tile, true);
                WChk("m11", !Offered(pawn, out why) && why == expected, "the heir was rentable from a caravan or got the wrong reason: " + why);
            }
            finally
            {
                world.lw_ward.Remove(ward);
                caravan?.RemovePawn(pawn);
                if (caravan?.Spawned == true) caravan.Destroy();
                if (Find.WorldPawns.Contains(pawn)) Find.WorldPawns.RemovePawn(pawn);
                if (!pawn.Spawned) GenSpawn.Spawn(pawn, cell, map);
            }
            WChk("m11", Offered(pawn, out _), "an ordinary colonist was refused");
            return null;
        }

        // That mod's three members as we know them, and versions that lack one.
        private sealed class MfmRaid : IncidentWorker_RaidEnemy { protected override bool TryExecuteWorker(IncidentParms parms) => false; }
        private sealed class MfmRaidGone : IncidentWorker_RaidEnemy { }
        private class MfmRaidPicks : IncidentWorker_RaidEnemy { public override bool FactionCanBeGroupSource(Faction f, IncidentParms parms, bool desperate = false) => true; }
        private sealed class MfmRaidBelow : MfmRaidPicks { protected override bool TryExecuteWorker(IncidentParms parms) => false; }
        private sealed class MfmRaidWayIn : IncidentWorker_RaidEnemy
        {
            public override void ResolveRaidArriveMode(IncidentParms parms) { }
            protected override bool TryExecuteWorker(IncidentParms parms) => false;
        }
        private sealed class MfmRaidNew : IncidentWorker_RaidEnemy
        {
            internal static int ran;
            protected override bool TryExecuteWorker(IncidentParms parms) => ++ran > 0;
        }
        private sealed class MfmRaidOther : IncidentWorker { protected override bool TryExecuteWorker(IncidentParms parms) => false; }
        private static class MfmSettings { public static bool enableIncidentRaid = true; }
        private static class MfmSettingsOther { public static int enableIncidentRaid = 1; }
        private static class MfmUtils { public static bool modernUSFM() => true; }
        private static class MfmUtilsOther { public static bool modernUSFM(Map map) => map != null; }

        /// <summary>m1: the adapter runs only on the members it knows; it is on exactly when that mod is there.</summary>
        private static string MfmChanged()
        {
            bool Known(Type worker, Type settings, Type utils) => MercenariesCompat.Resolve(worker, settings, utils, out _, out _) != null;
            WChk("m1", Known(typeof(MfmRaid), typeof(MfmSettings), typeof(MfmUtils)), "the members as we know them are not accepted");
            WChk("m1", !Known(null, typeof(MfmSettings), typeof(MfmUtils)), "accepted without the raid's worker");
            WChk("m1", !Known(typeof(MfmRaidGone), typeof(MfmSettings), typeof(MfmUtils)), "accepted a worker without a raid of its own");
            WChk("m1", !Known(typeof(MfmRaidOther), typeof(MfmSettings), typeof(MfmUtils)), "accepted a worker that is not an enemy raid");
            WChk("m1", !Known(typeof(MfmRaid), typeof(MfmSettingsOther), typeof(MfmUtils)), "accepted a switch that is not a bool");
            WChk("m1", !Known(typeof(MfmRaid), typeof(MfmSettings), typeof(MfmUtilsOther)), "accepted another question for the epoch");
            WChk("m1", !Known(typeof(MfmRaidBelow), typeof(MfmSettings), typeof(MfmUtils)), "accepted a worker whose base picks the people its own way");
            WChk("m1", !Known(typeof(MfmRaidWayIn), typeof(MfmSettings), typeof(MfmUtils)), "accepted a worker with a way in of its own");
            bool there = DwActive(MercenariesCompat.PackageId);
            WChk("m1", MercenariesCompat.Active == there, $"the mod is {(there ? "" : "not ")}active, the adapter is {(MercenariesCompat.Active ? "on" : "off")}");
            return null;
        }

        private static ref bool MfmSwitch => ref AccessTools.StaticFieldRefAccess<bool>(AccessTools.Field("aRandomKiwi.MFM.Settings:enableIncidentRaid"))();

        private static ref int MfmEpoch => ref AccessTools.StaticFieldRefAccess<int>(AccessTools.Field("aRandomKiwi.MFM.Settings:currentEpoch"))();

        /// <summary>Runs a case with one people who can pay and that mod's epoch set (1 medieval, on foot; 2 modern), and puts both back.</summary>
        private static string MfmWith(int epoch, Action<Map, Faction, IncidentDef> body)
        {
            Map map = Find.AnyPlayerHomeMap;
            IncidentDef def = DefDatabase<IncidentDef>.GetNamedSilentFail("MFM_Raid");
            if (map == null || def == null || !MercenariesCompat.Handles(def.Worker)) throw new InvalidOperationException($"no colony, or MFM_Raid is not the adapter's ({def?.Worker?.GetType().FullName ?? "no def"})");
            Faction payer = HostileHumanlike().FirstOrDefault(f => FactionState.IsSimulated(f) && Bridge.PartiesAllowed(f) && Bridge.PickSource(f, map.Tile, needStrength: true) != null
                && !LivingWorldComponent.Instance.TributeTruce(f) && ((IncidentWorker_RaidEnemy)def.Worker).FactionCanBeGroupSource(f, ModRaidParms(map)));
            if (payer == null) return MfmNoPayer;
            int before = MfmEpoch;
            try
            {
                MfmEpoch = epoch;
                MercenariesCompat.TestPayer = payer;
                body(map, payer, def);
            }
            finally
            {
                MercenariesCompat.TestPayer = null;
                MfmEpoch = before;
            }
            return null;
        }

        private static IncidentParms ModRaidParms(Map map, PawnsArrivalModeDef arrival = null)
        {
            IncidentParms parms = StorytellerUtility.DefaultParmsNow(IncidentCategoryDefOf.ThreatBig, map);
            parms.points = 600f;
            parms.raidArrivalMode = arrival;
            return parms;
        }

        private static WorldParty RaidBandFor(IncidentParms parms) => WorldParty.All.FirstOrDefault(p => RaidBands.Is(p.kind) && ReferenceEquals(p.deferredParms, parms));

        private static List<ChoiceLetter> NewRaidLetters(HashSet<Letter> before) => Find.LetterStack.LettersListForReading.OfType<ChoiceLetter>().Where(l => !before.Contains(l)).ToList();

        private static int hiredCaptive = -1;

        private static void MfmAfterReload()
        {
            if (hiredCaptive < 0) return;
            PrisonerRecord saved = LivingWorldComponent.Instance.prisoners.Find(r => r.pawn?.thingIDNumber == hiredCaptive);
            WChk("m2", saved != null && saved.lw_kind != HostageKind.Warlord && Figures.Of(saved.pawn) == null, "the hired prisoner is missing or a warlord after reload");
            if (saved != null) HomewardChecks.Forget(saved.pawn);
        }

        /// <summary>m2: the squad sets out from a town of the people who pay, with the points as asked; on arrival that mod makes its raid, of the same people. More than once: the mod draws anew each time.</summary>
        private static string MfmMarches(bool capture) => MfmWith(1, (map, payer, def) =>
        {
            LivingWorldComponent comp = LivingWorldComponent.Instance;
            for (int i = 0; i < (capture ? 1 : 4); i++)
            {
                IncidentParms parms = ModRaidParms(map);
                var letters = new HashSet<Letter>(Find.LetterStack.LettersListForReading);
                int lords = map.lordManager.lords.Count, pawns = map.mapPawns.AllPawnsSpawned.Count;
                UnmarchedRaids.LastLine = null;
                Why.storytellerAsks = parms; // as the storyteller fires it: only its own raids answer Why?
                bool ran;
                try { ran = def.Worker.TryExecute(parms); }
                finally { Why.storytellerAsks = null; }
                WorldParty band = RaidBandFor(parms);
                WChk("m2", ran && band != null, $"no squad set out (ran {ran}, log '{UnmarchedRaids.LastLine ?? "no line"}')");
                if (band == null) return;
                Settlement town = band.Origin;
                var parked = comp.figures.Where(f => f.role == FigureRole.Warlord && f.homeId == town.ID && f.Alive).ToList();
                bool bounties = LivingWorldMod.Settings.bounties;
                Figure leader = null;
                try
                {
                    foreach (Figure f in parked) f.homeId = -1;
                    if (!capture)
                    {
                        LivingWorldMod.Settings.bounties = false;
                        leader = WarbandChecks.FixtureWarlord(town);
                        WChk("m2", leader?.Available == true, "no free warlord for the paying town");
                    }
                    WChk("m2", band.deferredDef == def && band.Faction == payer && parms.faction == payer && band.Origin?.Faction == payer, $"the squad carries {band.deferredDef?.defName} of {band.Faction?.Name} from {band.Origin?.Label} ({band.Origin?.Faction?.Name}), the payer is {payer.Name}");
                    WChk("m2", parms.points == 600f && parms.raidArrivalMode == PawnsArrivalModeDefOf.EdgeWalkIn, $"it carries {parms.points:F0} points by {parms.raidArrivalMode?.defName}, expected 600 by EdgeWalkIn");
                    WChk("m2", map.lordManager.lords.Count == lords && map.mapPawns.AllPawnsSpawned.Count == pawns, "somebody is at the colony already");
                    WChk("m2", UnmarchedRaids.LastLine == null, $"the log says '{UnmarchedRaids.LastLine}' of a squad that marches");
                    string label = "LW_HiredSquadSpottedLabel".Translate(payer.Name).Resolve();
                    WChk("m2", NewRaidLetters(letters).Any(l => l.Label.Resolve() == label && l.Text.Resolve().Contains(band.Origin.Label)), $"no letter '{label}' that names {band.Origin?.Label}: {string.Join(" | ", NewRaidLetters(letters).Select(l => l.Label.Resolve()))}");
                    // 600 points as asked, up to 960 when that mod makes the raid: another word.
                    string spotted = NewRaidLetters(letters).FirstOrDefault(l => l.Label.Resolve() == label)?.Text.Resolve(), pane = band.GetInspectString();
                    foreach (string word in new[] { BandSize.Word(600f), BandSize.Word(960f) })
                        WChk("m2", spotted?.Contains(word) == true && pane.Contains(word, StringComparison.OrdinalIgnoreCase), $"'{word}' is missing: letter '{spotted}', pane '{pane}'");

                    letters = new HashSet<Letter>(Find.LetterStack.LettersListForReading);
                    bool arrived = band.kind.Worker.ArrivedAtDestination(band);
                    List<Pawn> squad = map.lordManager.lords.Where(l => Bridge.ContextOf(l)?.partyId == band.ID).SelectMany(l => l.ownedPawns).ToList();
                    ChoiceLetter told = NewRaidLetters(letters).FirstOrDefault(l => l.Label.Resolve() == "MFM_LetterMercRaid".Translate().Resolve());
                    Log.Message($"{WTag}m2: {payer.Name} from {band.Origin?.Label}: arrived {arrived}, {squad.Count} in the squad, {parms.points:F0} points, {parms.raidStrategy?.defName}");
                    WChk("m2", arrived && squad.Count > 0, $"no raid came of it (arrived {arrived}, {squad.Count} in the squad)");
                    WChk("m2", squad.All(p => p.Faction == payer), $"the raiders are of {string.Join(", ", squad.Select(p => p.Faction?.Name).Distinct())}, not of {payer.Name}");
                    WChk("m2", squad.All(p => Figures.Of(p)?.role != FigureRole.Warlord), "a hired fighter became or was replaced by the town's warlord");
                    WChk("m2", squad.Any(p => p.story?.Childhood?.defName == "MercenaryRecruit36"), "nobody in it is a mercenary of that mod");
                    WChk("m2", NewRaidLetters(letters).Count(l => l.def == LetterDefOf.ThreatBig) == 1, $"{NewRaidLetters(letters).Count(l => l.def == LetterDefOf.ThreatBig)} letters of a raid came, expected one");
                    WChk("m2", parms.points <= 960f, $"it came with {parms.points:F0} points, the letter spoke of 960 at most");
                    WChk("m2", told != null && Why.Answer(told) != null, told == null ? "that mod's letter did not come" : "its letter has no answer to Why?");
                    WChk("m2", LivingWorldMod.Settings.figures && squad.Count(p => p.RaceProps.Humanlike) >= Tuning.T.warlordMinFighters,
                        "the squad could not test warlord selection");
                    WChk("m2", squad.All(p => Figures.Of(p) == null) && Figures.RaidLeader(town.ID, payer.loadID) == leader && (capture || leader?.Available == true),
                        capture ? "a hire became the town's warlord" : "the town's warlord replaced a hire");
                    WChk("m2", Math.Abs(comp.contexts.Where(c => c.partyId == band.ID).Sum(c => c.strengthPaid) - band.strengthPaid) < 0.01f, "the squad lost its levy");
                    if (capture)
                    {
                        Pawn hire = squad.Where(p => p.RaceProps.Humanlike && Figures.Grown(p)).OrderByDescending(p => p.kindDef.combatPower).First();
                        hiredCaptive = hire.thingIDNumber;
                        hire.guest.SetGuestStatus(Faction.OfPlayer, GuestStatus.Prisoner);
                        hire.GetLord()?.RemovePawn(hire);
                        WChk("m2", Prisoners.RecordOf(hire) is { lw_kind: not HostageKind.Warlord } && Figures.Of(hire) == null, "captured a hire as a warlord");
                    }
                }
                finally
                {
                    LivingWorldMod.Settings.bounties = bounties;
                    WarbandChecks.DropWarlord(comp, leader);
                    foreach (Figure f in parked) f.homeId = town.ID;
                    BridgeChecks.RetireBand(map, band);
                }
            }
        });

        /// <summary>m3: a modern squad by drop pod comes at once, by the way that was drawn; one on foot in groups marches and keeps its way, also when that mod's epoch changes on the march.</summary>
        private static string MfmWaysIn() => MfmWith(2, (map, payer, def) =>
        {
            IncidentParms pods = ModRaidParms(map, PawnsArrivalModeDefOf.EdgeDrop);
            BridgeChecks.FireAtOnce(map, def.Worker, pods, out bool ran);
            WChk("m3", ran && pods.faction == payer && pods.raidArrivalMode == PawnsArrivalModeDefOf.EdgeDrop, $"by drop pod: ran {ran}, {pods.faction?.Name} by {pods.raidArrivalMode?.defName}, expected {payer.Name} by EdgeDrop");
            WChk("m3", UnmarchedRaids.LastLine?.Contains("it does not arrive on foot") == true, $"by drop pod: the log says '{UnmarchedRaids.LastLine}'");

            PawnsArrivalModeDef groups = DefDatabase<PawnsArrivalModeDef>.GetNamed("EdgeWalkInGroups");
            IncidentParms walk = ModRaidParms(map, groups);
            ran = def.Worker.TryExecute(walk);
            WorldParty band = RaidBandFor(walk);
            WChk("m3", ran && band != null, $"in groups: no squad set out (ran {ran})");
            if (band == null) return;
            try
            {
                bool arrived = band.kind.Worker.ArrivedAtDestination(band);
                WChk("m3", arrived && walk.raidArrivalMode == groups, $"in groups: arrived {arrived} by {walk.raidArrivalMode?.defName}");
            }
            finally { BridgeChecks.RetireBand(map, band); }

            IncidentParms older = ModRaidParms(map, groups);
            ran = def.Worker.TryExecute(older);
            band = RaidBandFor(older);
            WChk("m3", ran && band != null, $"in groups, another epoch: no squad set out (ran {ran})");
            if (band == null) return;
            try
            {
                MfmEpoch = 1; // MfmWith puts it back
                bool arrived = band.kind.Worker.ArrivedAtDestination(band);
                WChk("m3", arrived && older.raidArrivalMode == groups, $"in groups, another epoch: arrived {arrived} by {older.raidArrivalMode?.defName}, it set out by {groups.defName}");
            }
            finally { BridgeChecks.RetireBand(map, band); }
        });

        /// <summary>m4: marches off, a quest, no room, no town: the raid comes at once and the log says why. That mod's own switch off: nothing happens.</summary>
        private static string MfmAsBefore()
        {
            void AtOnce(string what, Map map, IncidentDef def, Faction payer, string reason)
            {
                IncidentParms parms = ModRaidParms(map);
                BridgeChecks.FireAtOnce(map, def.Worker, parms, out bool ran);
                WChk("m4", ran && UnmarchedRaids.LastLine?.Contains(reason) == true, $"{what}: ran {ran}, the log says '{UnmarchedRaids.LastLine}', not '{reason}'");
                if (payer != null) WChk("m4", parms.faction == payer, $"{what}: {parms.faction?.Name} came, {payer.Name} was drawn");
            }
            LivingWorldSettings settings = LivingWorldMod.Settings;
            // Modern: on foot by its medieval rule the mod's own raid logs an error of the game (the way in is set twice), which is not ours to judge.
            string skip = MfmWith(2, (map, payer, def) =>
            {
                bool march = settings.raidsAsWarBands;
                try
                {
                    settings.raidsAsWarBands = false;
                    AtOnce("marches off", map, def, null, "raids as war bands or parties on the world map are off");
                }
                finally { settings.raidsAsWarBands = march; }
                IncidentParms quest = ModRaidParms(map);
                quest.questTag = "LW_TestQuest";
                BridgeChecks.FireAtOnce(map, def.Worker, quest, out bool ran);
                WChk("m4", ran && UnmarchedRaids.LastLine?.Contains("it belongs to a quest") == true, $"of a quest: ran {ran}, the log says '{UnmarchedRaids.LastLine}'");
            });
            return skip ?? MfmWith(1, (map, payer, def) =>
            {
                int most = settings.maxParties;
                try
                {
                    settings.maxParties = 0;
                    AtOnce("no room", map, def, payer, "no room for another party");
                }
                finally { settings.maxParties = most; }
                List<CompSettlementLife> towns = LivingWorldComponent.Instance.StateFor(payer).settlements.Where(s => s.initialized).ToList();
                try
                {
                    foreach (CompSettlementLife s in towns) s.initialized = false;
                    AtOnce("no town", map, def, payer, "no town can send it");
                }
                finally
                {
                    foreach (CompSettlementLife s in towns) s.initialized = true;
                }
                bool on = MfmSwitch;
                try
                {
                    MfmSwitch = false;
                    IncidentParms parms = ModRaidParms(map);
                    int lords = map.lordManager.lords.Count;
                    bool ran = def.Worker.TryExecute(parms);
                    WChk("m4", !ran && RaidBandFor(parms) == null && map.lordManager.lords.Count == lords, $"its switch off: ran {ran}, a squad {(RaidBandFor(parms) != null ? "set out" : "did not set out")}");
                }
                finally { MfmSwitch = on; }
            });
        }

        /// <summary>A band of these people on its way to the colony, with a raid to run there; its levy is 50.</summary>
        private static WorldParty MfmLaunch(Map map, Faction f, IncidentDef def, IncidentParms parms)
        {
            Settlement town = Bridge.PickSource(f, map.Tile, needStrength: true);
            WorldParty band = WorldParty.Launch(LWPartyDefOf.LW_WarBand, f, town, map.Parent);
            town.GetComponent<CompSettlementLife>().garrison -= 50f;
            band.strength = parms.points;
            band.strengthPaid = 50f;
            band.deferredDef = def;
            band.deferredParms = parms;
            return band;
        }

        private static Faction MfmSender(Map map) => map == null ? null : HostileHumanlike().FirstOrDefault(f => FactionState.IsSimulated(f) && Bridge.PartiesAllowed(f)
            && !LivingWorldComponent.Instance.TributeTruce(f) && Bridge.PickSource(f, map.Tile, needStrength: true) != null);

        /// <summary>m5: a raid of any other mod is told in the log also while a band carries the same request; only a hired squad is on its way then.</summary>
        private static string MfmOthers()
        {
            Map map = Find.AnyPlayerHomeMap;
            Faction f = MfmSender(map);
            if (f == null) return MfmNoPayer;
            IncidentParms parms = BridgeChecks.RaidOf(map, f, PawnsArrivalModeDefOf.EdgeWalkIn);
            MfmLaunch(map, f, IncidentDefOf.RaidEnemy, parms);
            BridgeChecks.FireAtOnce(map, new BridgeChecks.OtherModsRaid { def = IncidentDefOf.RaidEnemy }, parms, out bool ran); // retires the band too
            WChk("m5", ran && UnmarchedRaids.LastLine?.Contains("another incident's own raid") == true, $"ran {ran}, the log says '{UnmarchedRaids.LastLine ?? "nothing"}'");
            return null;
        }

        /// <summary>m6, pi6: a squad of a save meets a version of its mod that we do not know: it turns back with its levy, and that raid does not run.</summary>
        private static string ChangedOnTheWay(string test, string raidName)
        {
            Map map = Find.AnyPlayerHomeMap;
            Faction f = MfmSender(map);
            if (f == null) return MfmNoPayer;
            MfmRaidNew.ran = 0;
            WorldParty band = MfmLaunch(map, f, new IncidentDef { defName = raidName, workerClass = typeof(MfmRaidNew) }, BridgeChecks.RaidOf(map, f, PawnsArrivalModeDefOf.EdgeWalkIn));
            try
            {
                bool arrived = band.kind.Worker.ArrivedAtDestination(band);
                WChk(test, !arrived && MfmRaidNew.ran == 0 && band.phase == PartyPhase.Returning && band.strength == 50f && band.deferredParms == null,
                    $"arrived {arrived}, the unknown raid ran {MfmRaidNew.ran} times, the band is {band.phase} with {band.strength:F0} of its 50");
            }
            finally { BridgeChecks.RetireBand(map, band); }
            return null;
        }

        /// <summary>m7, pi7: a squad of a save whose mod is gone loads without an error (an error fails the case), without a raid; with the mod there it keeps it.</summary>
        private static string GoneOnTheWay(string test, string raidName)
        {
            var band = (WorldParty)WorldObjectMaker.MakeWorldObject(LWPartyDefOf.LW_Party);
            band.kind = LWPartyDefOf.LW_WarBand;
            band.Tile = Find.AnyPlayerHomeMap.Tile;
            band.deferredDef = new IncidentDef { defName = raidName };
            band.deferredParms = new IncidentParms { points = 600f };
            WorldParty loaded = null;
            string file = Path.GetTempFileName();
            try
            {
                Scribe.saver.InitSaving(file, "Block");
                try { Scribe_Deep.Look(ref band, "band"); }
                finally { Scribe.saver.FinalizeSaving(); }
                Scribe.loader.InitLoading(file);
                try { Scribe_Deep.Look(ref loaded, "band"); }
                finally { Scribe.loader.FinalizeLoading(); }
            }
            finally { File.Delete(file); }
            IncidentDef there = DefDatabase<IncidentDef>.GetNamedSilentFail(raidName);
            WChk(test, loaded?.deferredParms?.points == 600f && loaded.deferredDef == there, $"loaded with {loaded?.deferredDef?.defName ?? "no raid"} and {loaded?.deferredParms?.points ?? 0f:F0} points, expected {there?.defName ?? "no raid"} and 600");
            WChk(test, there != null || !Bridge.ExecuteDeferred(loaded, ContextKind.Raid), "a raid came of a mod that is gone");
            return null;
        }

        /// <summary>m8: who took tribute pays no squad, by its worker's own question, so also not when the squad cannot march; nor does a people Combat Extended holds back.</summary>
        private static string MfmWhoPays() => MfmWith(1, (map, payer, def) =>
        {
            bool Can() => ((IncidentWorker_RaidEnemy)def.Worker).FactionCanBeGroupSource(payer, ModRaidParms(map));
            Dictionary<int, int> truces = AccessTools.FieldRefAccess<LivingWorldComponent, Dictionary<int, int>>("tributeTruces")(LivingWorldComponent.Instance);
            bool had = truces.TryGetValue(payer.loadID, out int until);
            try
            {
                truces[payer.loadID] = Find.TickManager.TicksGame + GenDate.TicksPerDay;
                WChk("m8", !Can(), $"{payer.Name} took tribute and can still pay a squad");
            }
            finally
            {
                if (had) truces[payer.loadID] = until;
                else truces.Remove(payer.loadID);
            }
            if (CeCompat.StrengthReady)
            {
                using (CeCompat.TestStrengthRecord(payer, 0f)) WChk("m8", !Can(), $"Combat Extended holds {payer.Name} back and it can still pay a squad");
            }
            Log.Message($"{WTag}m8: Combat Extended {(CeCompat.StrengthReady ? "asked" : "not there")}");
            WChk("m8", Can(), $"{payer.Name} can no longer pay a squad");
        });

        private static int modRaidFails;
        private static readonly List<float> modRaidTries = new List<float>();
        private static void SeeModRaidTry(IncidentParms __0) => modRaidTries.Add(__0.points);
        private static bool ModRaidSpot(ref bool __result)
        {
            if (modRaidFails-- <= 0) return true;
            return __result = false;
        }

        /// <summary>m9, pi9: that mod gives up while it makes the raid: it is asked again, from the points and the people that marched. Three times in vain, and the squad turns back.</summary>
        private static void RaidAgain(string test, Map map, Faction payer, IncidentDef def)
        {
            var harmony = new Harmony("urekd.livingworld.test.modraid");
            var raid = AccessTools.DeclaredMethod(def.Worker.GetType(), "TryExecuteWorker");
            var spot = AccessTools.Method(PawnsArrivalModeDefOf.EdgeWalkIn.Worker.GetType(), nameof(PawnsArrivalModeWorker.TryResolveRaidSpawnCenter));
            foreach (int fails in new[] { 1, 3 })
            {
                IncidentParms parms = ModRaidParms(map);
                bool ran = def.Worker.TryExecute(parms);
                WorldParty band = RaidBandFor(parms);
                WChk(test, ran && band != null, $"no squad set out (ran {ran})");
                if (band == null) return;
                float levy = band.strengthPaid, asked = parms.points;
                modRaidTries.Clear();
                modRaidFails = fails;
                try
                {
                    harmony.Patch(raid, prefix: new HarmonyMethod(typeof(CompatChecks), nameof(SeeModRaidTry)));
                    harmony.Patch(spot, prefix: new HarmonyMethod(typeof(CompatChecks), nameof(ModRaidSpot)));
                    bool arrived = band.kind.Worker.ArrivedAtDestination(band);
                    int squad = map.lordManager.lords.Where(l => Bridge.ContextOf(l)?.partyId == band.ID).SelectMany(l => l.ownedPawns).Count(p => p.Faction == payer);
                    string seen = $"{fails} failed: arrived {arrived}, {squad} in the squad, asked with {string.Join(", ", modRaidTries.Select(x => x.ToString("F0")))} points";
                    Log.Message($"{WTag}{test}: {seen}");
                    WChk(test, modRaidTries.Count == Math.Min(fails + 1, 3) && modRaidTries.All(x => x == asked), seen + $"; expected {Math.Min(fails + 1, 3)} times {asked:F0}");
                    WChk(test, fails == 1 ? arrived && squad > 0 : !arrived && squad == 0 && band.phase == PartyPhase.Returning && band.strength == levy, seen);
                }
                finally
                {
                    harmony.UnpatchAll(harmony.Id);
                    BridgeChecks.RetireBand(map, band);
                }
            }
        }

        /// <summary>m10: the player refuses the raise, and the hired mercenaries turn on the colony: they are no raid from a town, which pays nothing for them.</summary>
        private static string MfmRefused() => MfmWith(2, (map, payer, def) =>
        {
            List<CompSettlementLife> towns = LivingWorldComponent.Instance.StateFor(payer).settlements.Where(s => s.initialized).ToList();
            Pawn pawn = PawnGenerator.GeneratePawn(new PawnGenerationRequest(PawnKindDefOf.Colonist, Faction.OfPlayer, forceGenerateNewPawn: true, canGeneratePawnRelations: false));
            GenSpawn.Spawn(pawn, CellFinder.RandomSpawnCellForPawnNear(map.Center, map), map);
            var letter = (ChoiceLetter)LetterMaker.MakeLetter("test", "test", DefDatabase<LetterDef>.GetNamed("MFM_CLCounterOffer"));
            AccessTools.Field(letter.GetType(), "faction").SetValue(letter, payer);
            AccessTools.Field(letter.GetType(), "rogueMercs").SetValue(letter, new List<Pawn> { pawn });
            letter.disappearAtTick = Find.TickManager.TicksGame + GenDate.TicksPerDay; // taken away before that, it does not open itself
            Find.LetterStack.ReceiveLetter(letter);
            float before = towns.Sum(s => s.garrison);
            try
            {
                letter.Choices.ElementAt(1).action(); // pay, refuse, later
                Lord lord = pawn.GetLord();
                WChk("m10", pawn.Faction == payer && lord != null, $"the mercenary is of {pawn.Faction?.Name}, {(lord == null ? "without a lord" : "with one")}: the raise was not refused");
                WChk("m10", lord == null || Bridge.ContextOf(lord) == null, $"the mercenaries count as a raid from {Bridge.ContextOf(lord)?.originName}");
                pawn.Kill(null);
                if (lord != null && map.lordManager.lords.Contains(lord)) map.lordManager.RemoveLord(lord);
                WChk("m10", towns.Sum(s => s.garrison) == before, $"the towns of {payer.Name} paid {before - towns.Sum(s => s.garrison):F0} for a mercenary of the colony");
                WChk("m10", !MercenariesCompat.Answering, "the answer is still marked as running");
            }
            finally
            {
                if (Find.LetterStack.LettersListForReading.Contains(letter)) Find.LetterStack.RemoveLetter(letter);
                pawn.Corpse?.Destroy();
                if (pawn.Spawned) pawn.Destroy();
            }
        });
    }
}
