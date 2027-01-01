using LivingWorld.Testing;
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Xml.Linq;
using RimWorld;
using RimWorld.Planet;
using Verse;
using Verse.AI.Group;

namespace RemovalProbe
{
    /// <summary>
    /// Test only (tools/removal-check.sh), never shipped, no Harmony. Started with <c>-removal-probe=SaveName</c>: from the main menu it loads that
    /// save from a game that does not have Living World, prints every error of the load (normalized, for the script to compare against the
    /// load of a save that held nothing), and, when the save has a sidecar file (<c>SaveName.info</c>: the held town's settlement id and
    /// its client's faction id), checks the held town: it is a settlement of that faction, which is not hostile; a trade session with it
    /// opens and has tradeables; its map can be made, attacked and removed. Every pawn's ideo is registered. Then it saves, goes to the main
    /// menu and loads its own save again: no error at all. A sidecar file of a save with a minor faith the mod added to a faction
    /// (<c>minorFaction</c>, <c>minorIdeo</c>) wants the faction to still hold it; one with a kept pawn of the peoples part (<c>xenoPawn</c>, <c>xenoHash</c>) wants it to be a pawn of the same xenotype with genes. One with someone
    /// who was walking home (<c>walkerPawn</c>) wants them alive in the world's list. Every faction's faiths are checked in every save,
    /// before and after the reload. One of a save made under The Reeve (<c>reeve</c>) wants Cassandra as the storyteller, with every comp of her def, before and after the
    /// reload, and then an incident of hers within some days. One of a town the colony helped (<c>helpTown</c>, <c>helpFaction</c>, <c>helpGoodwill</c> and a faction's ID) wants the same owner and goodwill. It ends with <c>[LivingWorld:test] PASS|FAIL plan=removal</c>.
    /// </summary>
    [StaticConstructorOnStartup]
    public static class Starter
    {
        static Starter()
        {
            if (!GenCommandLine.TryGetCommandLineArg("removal-probe", out string save) || save.NullOrEmpty()) return;
            Probe.Save = Probe.Original = save;
            Log.Message("[LivingWorld:removal] probe armed for the save " + save);
            Probe.QueueLoad();
        }
    }

    public static class Probe
    {
        private const string OwnSave = "LW-removal-probe";

        internal static string Save, Original;
        private static int phase;
        private static int frames;
        private const int IncidentDays = 10;
        private static int waitFrom;
        private static bool done;
        private static string step = "load";
        private static HashSet<string> seen = new HashSet<string>();
        private static readonly List<string> problems = new List<string>();

        /// <summary>Loads the current save when the main menu is up: an empty long event, whose callback runs once it and everything queued before it are over.</summary>
        internal static void QueueLoad() => LongEventHandler.QueueLongEvent(() => { }, "LoadingLongEvent", false, null, showExtraUIInfo: false, callback: Load);

        private static void Load()
        {
            frames = 0;
            Log.Message($"[LivingWorld:removal] loading '{Save}' (phase {phase})");
            GameDataSaveLoader.LoadGame(Save);
        }

        private static string Normalize(string text)
        {
            string line = (text ?? "").Split('\n')[0];
            var sb = new System.Text.StringBuilder();
            foreach (char c in line) sb.Append(char.IsDigit(c) ? '#' : c);
            return sb.Length > 200 ? sb.ToString(0, 200) : sb.ToString();
        }

        private static List<string> Errors() => Log.Messages.Where(m => m.type == LogMessageType.Error).Select(m => Normalize(m.text)).Distinct().ToList();

        private static void Expect(bool ok, string what)
        {
            if (!ok) problems.Add(what);
        }

        /// <summary>Called every frame by the probe's game component.</summary>
        internal static void OnFrame()
        {
            if (Save == null || done || LongEventHandler.AnyEventNowOrWaiting || Find.CurrentMap == null || ++frames < 60) return;
            try
            {
                if (phase == 0) FirstLoad();
                else if (phase == 1) SecondLoad();
                else DaysPass();
            }
            catch (Exception e)
            {
                Log.Message($"[LivingWorld:removal] exception in the check '{step}' (phase {phase}): {e}");
                problems.Add($"{e.GetType().Name} in the check '{step}': {e.Message}");
                Finish();
            }
        }

        private static void FirstLoad()
        {
            step = "load errors";
            foreach (string e in Errors()) Log.Message("[LivingWorld:removal] load error: " + e);
            seen = new HashSet<string>(Errors());
            string info = Path.Combine(GenFilePaths.SavedGamesFolderPath, Save + ".info");
            if (File.Exists(info))
            {
                Dictionary<string, int> values = ReadInfo(info);
                if (values.ContainsKey("walkerPawn")) CheckWalker(values);
                if (values.ContainsKey("captive")) CheckTaken(values);
                else if (values.ContainsKey("settlement") || !values.ContainsKey("minorFaction") && !values.ContainsKey("reeve") && !values.ContainsKey("helpTown")) CheckHeldTown(values);
                if (values.ContainsKey("helpTown"))
                {
                    CheckHelpedTown(values);
                    Expect(!XDocument.Load(GenFilePaths.FilePathForSavedGame(Original)).Descendants().Any(n => !n.HasElements && n.Value == "LW_ColonyRaidedTown"), "the save says that the colony raided a town");
                }
                if (values.ContainsKey("reeve")) { CheckStoryteller(); RemovalLetters.Check(values, problems); }
                if (values.ContainsKey("minorFaction")) CheckMinorFaith(values);
                if (values.ContainsKey("xenoPawn")) CheckXenoPawn(values);
                if (Original == "LW-removal") CheckInvite(values);
            }
            else if (Original == "LW-removal") CheckInvite(new Dictionary<string, int>());
            else Log.Message("[LivingWorld:removal] no held town in this save: only the load and the ideos are checked");
            if (Original == "LW-removal") CheckPreparedInviteXml();
            step = "ideos";
            if (ModsConfig.IdeologyActive)
                foreach (Pawn p in PawnsFinder.AllMapsWorldAndTemporary_AliveOrDead)
                    if (p.RaceProps.Humanlike && !p.DevelopmentalStage.Baby() && (p.ideo?.Ideo == null || !Find.IdeoManager.IdeosListForReading.Contains(p.ideo.Ideo)))
                        problems.Add($"{p.LabelShort} has no registered ideo");
            CheckFactionFaiths();
            foreach (string e in Errors())
                if (!seen.Contains(e)) problems.Add("error after the load: " + e);
            if (problems.Count > 0)
            {
                Finish();
                return;
            }
            // Save, go back to the menu, load again: no error at all.
            step = "save";
            // The re-enabled game has no probe assembly. Leave its frame hook out of the copy.
            var components = Current.Game.components;
            int slot = components.FindIndex(c => c is ProbeGameComponent);
            var hook = components[slot];
            components.RemoveAt(slot);
            try { GameDataSaveLoader.SaveGame(OwnSave); }
            finally { components.Insert(slot, hook); }
            seen = new HashSet<string>(Errors());
            phase = 1;
            step = "reload";
            Save = OwnSave;
            GenScene.GoToMainMenu();
            QueueLoad();
        }

        /// <summary>The game alone has the kidnapped now: who is held is on the captors' list once, and who came home is on nobody's.</summary>
        private static void CheckTaken(Dictionary<string, int> values)
        {
            step = "the kidnapped";
            var listed = Find.FactionManager.AllFactionsListForReading.SelectMany(f => f.kidnapped.KidnappedPawnsListForReading.Select(p => (faction: f, pawn: p))).ToList();
            var held = listed.Where(k => k.pawn?.thingIDNumber == values["captive"]).ToList();
            Expect(held.Count == 1 && held[0].faction.loadID == values["faction"] && !held[0].pawn.Dead && held[0].pawn.Faction == Faction.OfPlayer && Find.WorldPawns.Contains(held[0].pawn),
                "the captive is not held once, by the captors and as one of the colony");
            Expect(!listed.Exists(k => k.pawn?.thingIDNumber == values["returned"]), "the captors list somebody who is home");
            Expect(Find.Maps.Exists(m => m.mapPawns.FreeColonists.Exists(p => p.thingIDNumber == values["returned"])), "who came home is not in the colony");
            step = "the game's ransom";
            var pick = typeof(IncidentWorker_RansomDemand).GetMethod("RandomKidnappedColonist", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
            Expect(((Pawn)pick.Invoke(new IncidentWorker_RansomDemand(), null))?.thingIDNumber == values["captive"], "the game cannot ask a ransom for the captive, or asks for somebody else");
        }

        private static Dictionary<string, int> ReadInfo(string info)
        {
            var values = new Dictionary<string, int>();
            foreach (string line in File.ReadAllLines(info))
            {
                string[] kv = line.Split('=');
                if (kv.Length == 2 && int.TryParse(kv[1], out int v)) values[kv[0]] = v;
            }
            return values;
        }

        /// <summary>
        /// What the mod leaves in the factions' faith lists must be ordinary: every faction's minor faiths exist (a list, no null, each one registered with the
        /// ideo manager), none twice, and none that is also its primary faith. Vanilla reads these lists by reference, so one gap is an error at every load.
        /// </summary>
        private static void CheckFactionFaiths()
        {
            if (!ModsConfig.IdeologyActive) return;
            step = "the faiths of the factions";
            foreach (Faction f in Find.FactionManager.AllFactionsListForReading)
            {
                if (f.ideos == null) continue;
                List<Ideo> minors = f.ideos.IdeosMinorListForReading;
                Expect(minors != null, $"{f.Name} has no list of minor faiths");
                if (minors == null) continue;
                Expect(minors.All(m => m != null && Find.IdeoManager.IdeosListForReading.Contains(m)), $"{f.Name} has a minor faith that is null or that the ideo manager does not know");
                Expect(minors.Distinct().Count() == minors.Count, $"{f.Name} holds a minor faith twice");
                Expect(f.ideos.PrimaryIdeo == null || !minors.Contains(f.ideos.PrimaryIdeo), $"{f.Name} holds its primary faith among its minors");
            }
        }

        /// <summary>The faction the mod added a minor faith to still holds it, as a minor and not as its primary.</summary>
        private static void CheckMinorFaith(Dictionary<string, int> values)
        {
            step = "the minor faith";
            if (!values.TryGetValue("minorFaction", out int factionId) || !values.TryGetValue("minorIdeo", out int ideoId))
            {
                problems.Add("the sidecar file does not name the faction and its minor faith");
                return;
            }
            Faction f = Find.FactionManager.AllFactionsListForReading.FirstOrDefault(x => x.loadID == factionId);
            Ideo ideo = Find.IdeoManager.IdeosListForReading.FirstOrDefault(i => i.id == ideoId);
            Expect(f?.ideos != null && ideo != null && f.ideos.IdeosMinorListForReading.Contains(ideo) && f.ideos.PrimaryIdeo != ideo,
                $"the faction no longer holds the minor faith the mod added (faction found {f != null}, faith found {ideo != null})");
        }

        /// <summary>
        /// The pawn the mod's peoples part made for a town (a xenotype outside its faction's set, kept in the world) is an ordinary pawn without the mod: it is
        /// there, it has genes, its xenotype is still the one it was made with (a silent fall back to the baseliner would show here) and it has genes.
        /// </summary>
        private static void CheckXenoPawn(Dictionary<string, int> values)
        {
            step = "the xeno pawn";
            if (!values.TryGetValue("xenoPawn", out int id) || !values.TryGetValue("xenoHash", out int hash))
            {
                problems.Add("the sidecar file does not name the xeno pawn and the hash of its xenotype");
                return;
            }
            Pawn p = PawnsFinder.AllMapsWorldAndTemporary_AliveOrDead.FirstOrDefault(x => x.thingIDNumber == id);
            Expect(p != null, $"the xeno pawn {id} is not in the game");
            if (p == null) return;
            Expect(p.genes != null, $"{p.LabelShort} has no gene tracker");
            if (p.genes == null) return;
            Expect(GenText.StableStringHash(p.genes.Xenotype?.defName ?? "") == hash, $"{p.LabelShort} is a {p.genes.Xenotype?.defName}, not the xenotype it was made with");
            Expect(p.genes.GenesListForReading.Count > 0, $"{p.LabelShort} has no genes");
            Log.Message($"[LivingWorld:removal] xeno pawn {p.LabelShort}: {p.genes.Xenotype?.defName}");
        }

        /// <summary>A town the colony helped against an attack (specs/town-threats.md) is a settlement of the same faction, without a map; that faction lives, and no goodwill has changed.</summary>
        private static void CheckHelpedTown(Dictionary<string, int> values)
        {
            step = "the town that was helped";
            Settlement s = Find.WorldObjects.Settlements.FirstOrDefault(x => x.ID == values["helpTown"]);
            Expect(s is { Spawned: true, HasMap: false } && s.Faction?.loadID == values.TryGetValue("helpFaction", -1), $"the town that was helped is gone, has a map or belongs to {s?.Faction?.Name ?? "nobody"}");
            Expect(s?.Faction is { defeated: false, leader: not null }, "the faction of the town that was helped is defeated or has no leader");
            int same = 0;
            foreach (Faction f in Find.FactionManager.AllFactionsListForReading)
            {
                if (!values.TryGetValue("helpGoodwill" + f.loadID, out int goodwill)) continue;
                int now = f.RelationWith(Faction.OfPlayer).baseGoodwill;
                Expect(now == goodwill, $"goodwill of {f.Name}: {goodwill} -> {now}");
                if (now == goodwill) same++;
            }
            Expect(same > 0, "the sidecar file names no goodwill");
            Log.Message($"[LivingWorld:removal] helped town {s?.Label} of {s?.Faction?.Name}: {same} factions with the same goodwill");
        }

        /// <summary>Whoever was walking home when the save was prepared (<c>walkerPawn</c>) is alive in the world's list, once.</summary>
        private static void CheckWalker(Dictionary<string, int> values)
        {
            step = "the walker";
            int id = values["walkerPawn"];
            List<Pawn> found = PawnsFinder.AllMapsWorldAndTemporary_AliveOrDead.Where(x => x.thingIDNumber == id).ToList();
            Expect(found.Count == 1 && !found[0].Dead && Find.WorldPawns.Contains(found[0]), $"the walker {id} is {found.Count} times in the game, alive {found.Count(x => !x.Dead)}, at tick {Find.TickManager.TicksGame}");
            if (found.Count == 1) Log.Message($"[LivingWorld:removal] walker {found[0].LabelShort} of {found[0].Faction?.Name ?? "nobody"} is alive in the world's list at tick {Find.TickManager.TicksGame}");
        }

        /// <summary>A save under The Reeve has Cassandra as its storyteller in a game without the mod, and she has all her comps: a def that did not load would leave none.</summary>
        private static void CheckStoryteller()
        {
            step = "the storyteller";
            Storyteller teller = Find.Storyteller;
            Expect(teller?.def == StorytellerDefOf.Cassandra, $"the storyteller is {teller?.def?.defName ?? "none"}, not Cassandra");
            if (teller?.def == null) return;
            int wanted = teller.def.comps.Count(c => c.Enabled);
            List<StorytellerComp> comps = teller.storytellerComps;
            Expect(wanted > 0 && comps != null && comps.Count == wanted, $"the storyteller has {comps?.Count ?? 0} comps, her def {wanted}");
            Expect(comps != null && comps.All(c => c?.props != null && c.GetType().Assembly == typeof(Storyteller).Assembly), "a comp of the storyteller has no properties or is not the game's own");
        }

        /// <summary>
        /// The last step of a save under The Reeve: the game runs until the storyteller fires an incident. Errors of these days are printed and do not fail the
        /// check: they are the game's own (the save has been written and loaded without the mod by now).
        /// </summary>
        private static void DaysPass()
        {
            step = "the days after the load";
            TickManager tm = Find.TickManager;
            tm.CurTimeSpeed = TimeSpeed.Paused; // ticked by hand
            var frame = Stopwatch.StartNew();
            while (frame.ElapsedMilliseconds < 80 && !LongEventHandler.AnyEventNowOrWaiting && Find.CurrentMap != null)
            {
                tm.DoSingleTick();
                bool fired = Find.Storyteller.LastIncidentTick > waitFrom;
                if (!fired && tm.TicksGame - waitFrom < IncidentDays * GenDate.TicksPerDay) continue;
                Expect(fired, $"the storyteller fired no incident in {IncidentDays} days");
                foreach (string e in Errors())
                    if (!seen.Contains(e)) Log.Message("[LivingWorld:removal] error in the days after the load: " + e);
                if (fired) Log.Message($"[LivingWorld:removal] {Find.Storyteller.def.defName} fired an incident {(tm.TicksGame - waitFrom) / (float)GenDate.TicksPerDay:F1} days after the load");
                Finish();
                return;
            }
        }

        private static void CheckHeldTown(Dictionary<string, int> values)
        {
            if (!values.TryGetValue("settlement", out int settlementId) || !values.TryGetValue("faction", out int factionId))
            {
                problems.Add("the sidecar file does not name the town and its faction");
                return;
            }
            step = "the town and its client";
            Settlement s = Find.WorldObjects.Settlements.FirstOrDefault(x => x.ID == settlementId);
            Expect(s != null && s.Faction != null && s.Faction.loadID == factionId && !s.Faction.IsPlayer, "the held town is not a settlement of its client");
            if (s == null || s.Faction == null) return;
            Faction f = s.Faction;
            Expect(!f.HostileTo(Faction.OfPlayer) && !f.defeated && f.leader != null, $"the client is {f.PlayerRelationKind}, defeated {f.defeated}, leader {f.leader?.LabelShort ?? "none"}");
            CheckTrade(s);
            // The map as an attack makes it, then removed.
            step = "the town's map";
            Map map = GetOrGenerateMapUtility.GetOrGenerateMap(s.Tile, new IntVec3(150, 1, 150), null);
            Expect(map != null, "the town's map could not be made");
            step = "attacking the town";
            TaggedString letter = "";
            SettlementUtility.AffectRelationsOnAttacked(s, ref letter);
            step = "removing the town's map";
            if (map != null) Current.Game.DeinitAndRemoveMap(map, false);
        }

        /// <summary>
        /// A trade session with the town, as the game opens one: a settlement is traded with by a caravan (its <c>ColonyThingsWillingToBuy</c> asks the
        /// negotiator's caravan), so one is made at the town's tile with a pawn of its own, and both are gone again afterwards.
        /// </summary>
        private static void CheckTrade(Settlement s)
        {
            step = "the trade session: making a caravan";
            Pawn negotiator = PawnGenerator.GeneratePawn(PawnKindDefOf.Colonist, Faction.OfPlayer);
            Caravan caravan = CaravanMaker.MakeCaravan(new[] { negotiator }, Faction.OfPlayer, s.Tile, addToWorldPawnsIfNotAlready: true);
            try
            {
                step = "the trade session: setting it up";
                TradeSession.SetupWith(s, negotiator, giftMode: false);
                step = "the trade session: its tradeables";
                Expect(TradeSession.deal != null && TradeSession.deal.AllTradeables.Count > 0, "a trade session with the town has no tradeables");
            }
            finally
            {
                TradeSession.Close();
                caravan.RemoveAllPawns();
                Find.WorldObjects.Remove(caravan);
                if (Find.WorldPawns.Contains(negotiator)) Find.WorldPawns.RemoveAndDiscardPawnViaGC(negotiator);
            }
        }

        private static void CheckInvite(Dictionary<string, int> values)
        {
            step = "invitation ownership";
            int before = problems.Count;
            if (!values.TryGetValue("inviteWorldPawn", out int worldId)
                || !values.TryGetValue("inviteVisitingPawn", out int visitId)
                || !values.TryGetValue("inviteChild", out int childId)
                || !values.TryGetValue("inviteMapParent", out int mapId)
                || !values.TryGetValue("inviteLord", out int lordId)
                || !values.TryGetValue("inviteNativeLetter", out int nativeId)
                || !values.TryGetValue("inviteFamilyLetter", out int familyId))
            {
                problems.Add("invitation ownership IDs missing from the prepared sidecar");
                Log.Message($"[LivingWorld:removal] invite phase={phase} FAIL missing sidecar IDs");
                return;
            }
            Map map = Find.Maps.Find(m => m.Parent?.ID == mapId);
            Pawn world = Find.WorldPawns.AllPawnsAlive.FirstOrDefault(p => p.thingIDNumber == worldId);
            Pawn visiting = map?.mapPawns.AllPawnsSpawned.FirstOrDefault(p => p.thingIDNumber == visitId);
            Pawn child = map?.mapPawns.AllPawnsSpawned.FirstOrDefault(p => p.thingIDNumber == childId);
            Lord lord = map?.lordManager.lords.FirstOrDefault(l => l.loadID == lordId);
            List<Pawn> worldPawns = Find.WorldPawns.AllPawnsAliveOrDead;
            Expect(world != null && !world.Dead && !world.Spawned && world.holdingOwner == null && world.GetLord() == null
                && Find.WorldPawns.ForcefullyKeptPawns.Contains(world) && worldPawns.Count(p => p.thingIDNumber == worldId) == 1,
                "open invitation parent lost its unique living vanilla world owner");
            Expect(visiting != null && !visiting.Dead && visiting.holdingOwner == map.spawnedThings
                && lord?.LordJob?.GetType() == typeof(LordJob_VisitColony) && visiting.GetLord() == lord && visiting.Faction == lord.faction
                && lord.ownedPawns.Count(p => p == visiting) == 1 && worldPawns.All(p => p.thingIDNumber != visitId)
                && Find.Maps.Sum(m => m.lordManager.lords.Sum(l => l.ownedPawns.Count(p => p.thingIDNumber == visitId))) == 1,
                "committed parent lost its unique Core map owner or visiting lord");
            Expect(visiting?.guest?.GetType() == typeof(Pawn_GuestTracker) && visiting.guest.HostFaction == null
                && visiting.guest.GuestStatus == GuestStatus.Guest, "committed parent lost its ordinary vanilla guest tracker");
            Expect(child != null && world != null && visiting != null && child.relations.DirectRelationExists(PawnRelationDefOf.Parent, world)
                && child.relations.DirectRelationExists(PawnRelationDefOf.Parent, visiting), "vanilla parent relations did not survive");
            Expect(child != null && new[] { world, visiting, child }.All(p => p != null &&
                p.needs?.mood?.thoughts?.memories?.Memories.Any(m => m.def?.defName == "LW_FamilyVisit") != true),
                "child missing or an invitation family thought survived");
            Expect(InviteLetterSurvived(nativeId, LetterDefOf.NeutralEvent, visiting)
                && InviteLetterSurvived(familyId, LetterDefOf.PositiveEvent, visiting, child), "vanilla arrival or family letter lost its exact targets");
            Log.Message($"[LivingWorld:removal] invite phase={phase} {(problems.Count == before ? "PASS" : "FAIL")} world={worldId} visiting={visitId} child={childId} map={mapId} lord={lordId}");
        }

        private static bool InviteLetterSurvived(int id, LetterDef def, params Pawn[] pawns)
        {
            Letter letter = Find.LetterStack.LettersListForReading.FirstOrDefault(l => l.ID == id);
            return letter != null && letter.def == def && letter.GetType().Assembly == typeof(Letter).Assembly
                && Find.Archive.Contains(letter) && pawns.All(p => p != null && letter.lookTargets?.targets.Any(t => t.Thing == p) == true);
        }

        private static void CheckPreparedInviteXml()
        {
            var xml = XDocument.Load(GenFilePaths.FilePathForSavedGame(Original));
            Expect(!xml.Descendants("lw_invitation").Any(n => n.HasElements)
                && !xml.Descendants("lw_inviteCooldowns").Any(n => n.Descendants("li").Any())
                && !xml.Descendants("def").Any(n => n.Value == "LW_FamilyVisit" || n.Value == "LW_ArrivalHold")
                && !xml.Descendants("contexts").Elements("li").Any(n => (string)n.Element("kind") == "Visit")
                && !xml.Descendants().Attributes("Class").Any(a => a.Value == "LivingWorld.WorldParty" || a.Value == "LivingWorld.ChoiceLetter_ArrivalHold"),
                "prepared XML retained an invitation, visit context, cooldown, party, hold letter or family memory");
        }

        private static void SecondLoad()
        {
            step = "the probe's own save";
            CheckFactionFaiths();
            // The minor faith the mod added must also survive the probe's own save and load (the sidecar file belongs to the original save).
            string info = Path.Combine(GenFilePaths.SavedGamesFolderPath, Original + ".info");
            bool reeve = false;
            if (File.Exists(info))
            {
                Dictionary<string, int> values = ReadInfo(info);
                reeve = values.ContainsKey("reeve");
                if (values.ContainsKey("walkerPawn")) CheckWalker(values);
                if (reeve) { CheckStoryteller(); RemovalLetters.Check(values, problems); }
                if (values.ContainsKey("minorFaction")) CheckMinorFaith(values);
                if (values.ContainsKey("xenoPawn")) CheckXenoPawn(values);
                if (values.ContainsKey("helpTown")) CheckHelpedTown(values);
                if (Original == "LW-removal") CheckInvite(values);
            }
            else if (Original == "LW-removal") CheckInvite(new Dictionary<string, int>());
            foreach (string e in Errors())
                if (!seen.Contains(e)) problems.Add("error loading the probe's own save: " + e);
            if (reeve && problems.Count == 0)
            {
                seen = new HashSet<string>(Errors());
                waitFrom = Find.TickManager.TicksGame;
                phase = 2;
                return;
            }
            Finish();
        }

        private static void Finish()
        {
            done = true;
            Log.Message($"[LivingWorld:test] {(problems.Count == 0 ? "PASS" : "FAIL")} plan=removal save={Original} {(problems.Count > 0 ? "PROBLEMS: " + string.Join("; ", problems) : "")}");
            Root.Shutdown();
        }
    }

    /// <summary>The probe's frame hook: a game component exists in every game, also one loaded from a save made without it.</summary>
    public class ProbeGameComponent : GameComponent
    {
        public ProbeGameComponent(Game game)
        {
        }

        public override void LoadedGame()
        {
            if (Probe.Original is "LW-reeve-raw" or "LW-reeve") Find.TickManager.CurTimeSpeed = TimeSpeed.Paused;
        }

        public override void GameComponentUpdate() => Probe.OnFrame();
    }
}
