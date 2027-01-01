using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Xml.Linq;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace LivingWorld.Testing;

/// <summary>Plan "upgrade" (tools/upgrade-check.sh): a save an earlier release made is loaded from the main menu and played with this
/// build; what the old save held is read from the save file itself, never faked.</summary>
internal static partial class UpgradeChecks
{
    internal const string Plan = "upgrade";
    private const int DeathWindowDays = 2;

    private static readonly List<string> problems = new();

    // What the save file held (read before the game loads it).
    private static bool haveBefore;
    private static readonly Dictionary<int, int> leaderBefore = new(); // faction load id -> thing id number of its leader (factions that
    // had one, not defeated)
    private static readonly Dictionary<int, (string id, int num)> leaderCandidates = new();
    private static int partiesBefore;
    private static (int rebellion, int renewal) cooldownsBefore;
    private static string settingsFile;
    private static XElement settingsXml;

    // What the game held right after the load.
    private static int startTick;
    private static readonly Dictionary<int, (int tile, PartyPhase phase)> partyAtLoad = new();
    private static readonly Dictionary<int, int> leaderAtLoad = new();
    private static float expectedDeaths;
    private static Dictionary<string, int> launchedAtLoad;
    private static int npcLaunchedAtLoad, campsAtLoad, pityAtLoad, collapsesAtLoad, techLossesAtLoad, eraChangesAtLoad, rulerDeathsAtLoad;
    private static bool windowDone;
    private static int noTileLaunches, legendsAtLoad;
    private static bool settingsExpected;
    private static bool campEverAtLoad;
    private static string pitySnapshot; // the camp inputs on the pity day: set once, judged at the end
    private static int opportunities, nearRefusals, successfulPity, attemptsBefore;
    private static bool dueNow;
    private static string roundTripBefore;
    private static bool reloadSeen;

    internal static void Register()
    {
        if (AutoTest.NamedHistory)
        {
            RegisterHistory(true);
            return;
        }
        if (AutoTest.Plan != Plan) return;
        if (AutoTest.LoadSaveName == null)
        {
            problems.Add("plan upgrade needs -livingworld-loadsave=<save name>");
            AutoTest.Checks.Add(() => problems);
            return;
        }
        try
        {
            ReadSave(AutoTest.LoadSaveName);
            ReadSettingsFile();
            RegisterHistory(false);
            RegisterWhy();
            RegisterSides();
        }
        catch (Exception e)
        {
            Fail("read-save", $"the old save could not be read: {e.Message}");
        }
        // Observation only: how many camp launches found no tile (Camps.TryLaunch returns false only then). The game counts none
        // (StatNoTile is the band that arrived and found none).
        var camps = new Harmony("urekd.livingworld.test.upgrade");
        camps.Patch(AccessTools.Method(typeof(Camps), "SpawnStep"),
            prefix: new HarmonyMethod(typeof(UpgradeChecks), nameof(SnapshotPityDay)),
            postfix: new HarmonyMethod(typeof(UpgradeChecks), nameof(EndPityDay)));
        camps.Patch(AccessTools.Method(typeof(Camps), "TryLaunch"), postfix: new HarmonyMethod(typeof(UpgradeChecks), nameof(CountNoTileLaunch)));
        AutoTest.OnBegin.Add(AtLoad);
        if (releasedAction != null) AutoTest.OnBegin.Add(releasedAction);
        AutoTest.Hourly.Add(Hourly);
        AutoTest.Hourly.Add(WatchThreats);
        AutoTest.BeforeSave.Add(() => roundTripBefore = Snapshot());
        AutoTest.AfterReload.Add(AfterReload);
        AutoTest.Checks.Add(AtEnd);
    }

    private static void CountNoTileLaunch(bool __result, bool near, bool pity)
    {
        if (!__result) noTileLaunches++;
        if (!dueNow || !near || !pity) return;
        if (__result) successfulPity++;
        else nearRefusals++;
    }

    // ---- Logging
    // -------------------------------------------------------------------------------------------------------------------------------------

    private static void Pass(string name, string detail) => LWLog.Message($"[LivingWorld:upgrade] PASS {name}: {detail}");

    private static void Info(string name, string detail) => LWLog.Message($"[LivingWorld:upgrade] INFO {name}: {detail}");

    private static void Fail(string name, string detail)
    {
        LWLog.Message($"[LivingWorld:upgrade] FAIL {name}: {detail}");
        problems.Add($"{name}: {detail}");
    }

    private static void Case(string name, bool ok, string detail)
    {
        if (ok) Pass(name, detail);
        else Fail(name, detail);
    }

    // ---- The old save and settings file, read as files
    // ---------------------------------------------------------------------------------------------------

    private static void ReadSave(string name)
    {
        string path = GenFilePaths.FilePathForSavedGame(name);
        XElement root = XDocument.Load(path).Root;
        XElement game = root.Element("game");
        ReadHistory(game);
        LWLog.Message($"[LivingWorld:upgrade] old save {name}: {new FileInfo(path).Length / 1024} KB, scribe version {root.Element("meta")?.Element("gameVersion")?.Value}, mods {string.Join(",", root.Element("meta")?.Element("modIds")?.Elements("li").Select(e => e.Value) ?? Array.Empty<string>())}");
        XElement component = game?.Element("world")?.Element("components")?.Elements("li")
            .SingleOrDefault(e => (string)e.Attribute("Class") == typeof(LivingWorldComponent).FullName)
            ?? throw new InvalidDataException("missing Living World component");
        ReadThreats(component);
        if (name == "fighters21") ReadFighters(game);
        if (name == "captives20") ReleasedCase(name, () => Captives(component));
        if (name == "orders21") ReleasedCase(name, () => Orders(component));
        if (name is "history052" or "war21") ReleasedCase(name, () => OldEvents(game, component, name == "war21"));
        if (name == "forests01") ReadForests(game);
        // Compare against the released format independently of the current definition of Never.
        cooldownsBefore = ((int?)component.Element("lastRebellion") ?? int.MinValue / 2,
                           (int?)component.Element("lastRenewal") ?? int.MinValue / 2);
        XElement factions = game?.Element("world")?.Element("factionManager")?.Element("allFactions");
        if (factions == null) throw new InvalidDataException("no factionManager/allFactions in the save");
        foreach (XElement f in factions.Elements("li"))
        {
            int loadId = int.TryParse(f.Element("loadID")?.Value, out int id) ? id : 0; // loadID 0 is not written
            string leader = f.Element("leader")?.Value;
            bool defeated = string.Equals(f.Element("defeated")?.Value, "true", StringComparison.OrdinalIgnoreCase); // Scribe writes
            // bool.ToString(): "True"
            if (defeated || leader.NullOrEmpty() || leader == "null" || !leader.StartsWith("Thing_", StringComparison.Ordinal)) continue;
            int digits = leader.Length - 1;
            while (digits >= 0 && char.IsDigit(leader[digits])) digits--;
            if (int.TryParse(leader.Substring(digits + 1), out int thingId)) leaderCandidates[loadId] = (leader.Substring(6), thingId);
        }
        // Only leaders alive in the save count as "before": a dead leader not yet replaced (or a fallen faction's) is not a ruler the load
        // must keep.
        XElement pawnsDead = game.Element("world")?.Element("worldPawns")?.Element("pawnsDead");
        var deadIds = new HashSet<string>((pawnsDead?.Elements("li") ?? Enumerable.Empty<XElement>()).Select(e => e.Value.StartsWith("Thing_", StringComparison.Ordinal) ? e.Value.Substring(6) : e.Element("id")?.Value).Where(v => v != null));
        int deadLeaders = 0;
        foreach (KeyValuePair<int, (string id, int num)> kv in leaderCandidates)
        {
            if (deadIds.Contains(kv.Value.id)) deadLeaders++;
            else leaderBefore[kv.Key] = kv.Value.num;
        }

        partiesBefore = (game.Element("world")?.Element("worldObjects")?.Element("worldObjects")?.Elements("li") ?? Enumerable.Empty<XElement>())
            .Count(e => (string)e.Attribute("Class") == "LivingWorld.WorldParty");
        haveBefore = true;
        LWLog.Message($"[LivingWorld:upgrade] before (read from the save file): rulers={leaderBefore.Count} (dead leaders left out: {deadLeaders}) worldParties={partiesBefore}");
    }

    /// <summary>The settings file the old release wrote, if there is one (a missing file is the player who never opened the settings: every
    /// key is its default).</summary>
    private static void ReadSettingsFile()
    {
        settingsExpected = GenCommandLine.CommandLineArgPassed("livingworld-settings-expected");
        LivingWorldMod mod = LoadedModManager.GetMod<LivingWorldMod>();
        settingsFile = (string)HarmonyLib.AccessTools.Method(typeof(LoadedModManager), "GetSettingsFilename").Invoke(null, new object[] { mod.Content.FolderName, mod.GetType().Name });
        if (!File.Exists(settingsFile))
        {
            LWLog.Message($"[LivingWorld:upgrade] settings file {Path.GetFileName(settingsFile)}: absent ({(settingsExpected ? "values were expected" : "defaults")})");
            return;
        }
        settingsXml = XDocument.Load(settingsFile).Root?.Element("ModSettings");
        string[] keys = settingsXml?.Elements().Select(e => e.Name.LocalName).ToArray() ?? Array.Empty<string>();
        LWLog.Message($"[LivingWorld:upgrade] settings file {Path.GetFileName(settingsFile)}: {keys.Length} keys; has worldTraffic={keys.Contains("worldTraffic")} banditCamps={keys.Contains("banditCamps")} npcVisitors={keys.Contains("npcVisitors")}");
    }

    // ---- Right after the load (before the first tick)
    // ----------------------------------------------------------------------------------------------------

    private static void AtLoad()
    {
        startTick = Find.TickManager.TicksGame;
        LivingWorldComponent comp = LivingWorldComponent.Instance;
        LWLog.Message($"[LivingWorld:upgrade] loaded: tick {startTick} (day {GenDate.DaysPassed}), factions {Find.FactionManager.AllFactionsListForReading.Count}, towns {comp.activeSettlements.Count}, worldParties {WorldParty.All.Count}");
        Case("history-cooldowns", cooldownsBefore == (comp.lastRebellionTick, comp.lastRenewalTick),
            $"saved {cooldownsBefore}, loaded ({comp.lastRebellionTick}, {comp.lastRenewalTick})");
        CheckSettings(comp);
        CheckRulersAtLoad(comp);
        CheckPartiesAtLoad();
        CheckStateSane("load", comp);
        ThreatsAtLoad(comp);
        legendsAtLoad = comp.legends?.Count ?? 0;
        campEverAtLoad = comp.campEver;
        RoadChecks.ExemptSavedCaravans();
        launchedAtLoad = new Dictionary<string, int>(WorldParty.StatLaunchedBy);
        npcLaunchedAtLoad = NpcVisits.StatLaunched;
        campsAtLoad = Camps.StatSpawned;
        pityAtLoad = Camps.StatPity;
        collapsesAtLoad = DeepTotals.Collapses;
        techLossesAtLoad = DeepTotals.TechLosses;
        eraChangesAtLoad = DeepTotals.EraChanges;
        rulerDeathsAtLoad = DeepTotals.RulerDeaths;
    }

    /// <summary>The field a settings key names: the field's own name, except keys saved under another name (overlayMode,
    /// mapDetail, relationMarks, relationMarksLast, historyTimeLapse).</summary>
    private static FieldInfo SettingsField(string key) => typeof(LivingWorldSettings).GetField(key switch
    {
        "overlayMode" => nameof(LivingWorldSettings.overlayModeRaw),
        "mapDetail" => nameof(LivingWorldSettings.mapDetailRaw),
        "relationMarks" => nameof(LivingWorldSettings.relationMarksRaw),
        "relationMarksLast" => nameof(LivingWorldSettings.relationMarksLastRaw),
        "historyTimeLapse" => nameof(LivingWorldSettings.historyTimeLapseRaw),
        _ => key,
    }, BindingFlags.Public | BindingFlags.Instance);

    private static object ParseSetting(FieldInfo f, string text)
    {
        Type t = f.FieldType;
        if (t == typeof(bool)) return bool.Parse(text.Trim().ToLowerInvariant()); // Scribe writes "False"
        if (t.IsEnum) return Enum.Parse(t, text.Trim(), true);
        return Convert.ChangeType(text, t, System.Globalization.CultureInfo.InvariantCulture);
    }

    internal static float ExpectedCampFrequency(XElement settings)
    {
        if (settings.Element("banditCamps") is XElement enabled && !bool.Parse(enabled.Value)) return 0f;
        float frequency = settings.Element("banditCampFrequency") is XElement slider
            ? float.Parse(slider.Value, System.Globalization.CultureInfo.InvariantCulture) : 1f;
        return LivingWorldSettings.NormalizeBanditCampFrequency(frequency);
    }

    // Keys of the file are compared with what the game resolved; every other key must be the default of this build (the file keeps only
    // what differs from it).
    private static void CheckSettings(LivingWorldComponent comp)
    {
        LivingWorldSettings s = LivingWorldMod.Stored;
        bool inEffect = ReferenceEquals(LivingWorldMod.Settings, s);
        Case("settings-file", settingsXml != null || !settingsExpected, settingsXml != null ? $"{settingsFile} read, {settingsXml.Elements().Count()} keys" : settingsExpected ? $"the settings file {settingsFile} is absent, but the script wrote one: the game reads another name" : "no file, no values expected");
        var wrong = new List<string>();
        var dropped = new List<string>();
        var fileKeys = new HashSet<string>();
        int compared = 0;
        foreach (XElement e in settingsXml?.Elements() ?? Enumerable.Empty<XElement>())
        {
            string key = e.Name.LocalName;
            if (key is "banditCamps" or "banditCampFrequency")
            {
                if (!fileKeys.Add(nameof(LivingWorldSettings.banditCampFrequency))) continue;
                compared++;
                try
                {
                    float expected = ExpectedCampFrequency(settingsXml);
                    if (expected != s.banditCampFrequency) wrong.Add($"camp frequency: expected {expected}, game {s.banditCampFrequency}");
                }
                catch (FormatException) { wrong.Add("unreadable camp switch or frequency"); }
                continue;
            }
            fileKeys.Add(key);
            FieldInfo f = SettingsField(key);
            if (f != null) fileKeys.Add(f.Name); // a key saved under another name (mapDetail -> mapDetailRaw) is in the file too
            if (f == null)
            {
                dropped.Add(key);
                continue;
            }
            compared++;
            try
            {
                object want = ParseSetting(f, e.Value), have = f.GetValue(s);
                if (!Equals(want, have)) wrong.Add($"{key}: file {e.Value}, game {have}");
            }
            catch (Exception ex)
            {
                wrong.Add($"{key}: file value {e.Value} unreadable ({ex.GetType().Name})");
            }
        }
        // Missing traffic and recovery keys have promised defaults. Use the current defaults for other absent keys.
        LivingWorldSettings fresh = new();
        fresh.worldTraffic = WorldTraffic.Busy;
        fresh.landRecovers = true;
        // Fresh installs opt in. An older settings file with the switch omitted means off.
        if (settingsXml != null) fresh.frontierExpeditions = false;
        var skip = new HashSet<string> { nameof(LivingWorldSettings.showBorders), nameof(LivingWorldSettings.overlayModeRaw), nameof(LivingWorldSettings.overlayCommodity), nameof(LivingWorldSettings.historyTimeLapseRaw) };
        int defaults = 0;
        foreach (FieldInfo f in typeof(LivingWorldSettings).GetFields(BindingFlags.Public | BindingFlags.Instance))
        {
            if (skip.Contains(f.Name) || fileKeys.Contains(f.Name) || !(f.FieldType.IsPrimitive || f.FieldType.IsEnum)) continue;
            defaults++;
            if (!Equals(f.GetValue(fresh), f.GetValue(s))) wrong.Add($"{f.Name}: not in the file, default {f.GetValue(fresh)}, game {f.GetValue(s)}");
        }
        Case("settings-values", wrong.Count == 0 && inEffect, $"{compared} file keys equal the game's value, {defaults} other keys are this build's default; Settings is Stored={inEffect}{(wrong.Count > 0 ? "; wrong: " + string.Join("; ", wrong) : "")}");
        if (dropped.Count > 0) Info("settings-dropped", $"dropped key, ignored on read: {string.Join(", ", dropped)} (this build has no such setting)");
        Info("settings-new", $"worldTraffic={s.worldTraffic} (factor {PartyBudget.TrafficFactor()}) banditCampFrequency={s.banditCampFrequency} npcVisitors={s.npcVisitors}");
        // Deep history has no setting of its own: the years setting above and the tuning def, which carries the ruler death chances and the
        // collapse numbers.
        LivingWorldTuningDef t = Tuning.T;
        Case("settings-deephistory-tuning", t != null && t.rulerDeathAt55 > 0f && t.rulerDeathAt80 > 0f, $"rulerDeathMinAge={t?.rulerDeathMinAge} at55={t?.rulerDeathAt55} at80={t?.rulerDeathAt80} (no setting key: deep history rides on historyYears and the def)");
    }

    private static List<Faction> RulerFactions() => Find.FactionManager.AllFactionsListForReading.Where(f => !f.IsPlayer && !f.defeated).ToList();

    private static void CheckRulersAtLoad(LivingWorldComponent comp)
    {
        List<Faction> factions = RulerFactions();
        int living = 0, changed = 0, missing = 0;
        foreach (Faction f in factions)
        {
            Pawn leader = f.leader;
            if (leader != null && !leader.Dead) living++;
            leaderAtLoad[f.loadID] = leader?.thingIDNumber ?? -1;
        }
        foreach (KeyValuePair<int, int> kv in leaderBefore)
        {
            Faction f = factions.Find(x => x.loadID == kv.Key);
            if (f == null) missing++;
            else if (f.leader == null || f.leader.Dead || f.leader.thingIDNumber != kv.Value) changed++;
        }
        Case("rulers-load", haveBefore && leaderBefore.Count > 0 && living >= leaderBefore.Count && changed == 0 && missing == 0,
            $"leaders alive in the save={leaderBefore.Count} living leaders after the load={living} changedAtLoad={changed} factionsGone={missing}");
        // The yearly death chance of each ruler (deep history), summed over the death window: the chance a wave would have to beat.
        float perWindow = DeathWindowDays / (float)GenDate.DaysPerYear;
        var ages = new List<string>();
        foreach (Faction f in factions)
        {
            Pawn leader = f.leader;
            if (leader == null || leader.Dead) continue;
            // The loaded list itself: the component's index is built at the first tick, and StateFor before that would make a second state
            // for each faction.
            FactionState fs = comp.factionStates.Find(x => x != null && x.factionId == f.loadID);
            if (fs == null) continue;
            float years = Rulers.AgeDays(fs, leader, SimClock.Now) / (float)GenDate.DaysPerYear;
            float hazard = Rulers.DeathHazard(years);
            expectedDeaths += hazard * perWindow;
            if (hazard > 0f) ages.Add($"{years:F0}y:{hazard:P1}");
        }
        Info("rulers-hazard", $"expected age deaths in {DeathWindowDays} days {expectedDeaths:F3} from {ages.Count} rulers at risk ({string.Join(" ", ages)}); rulerRollTick set on {comp.factionStates.Count(x => x.rulerRollTick != FactionState.Never)} of {comp.factionStates.Count} states at load");
    }

    private static void CheckPartiesAtLoad()
    {
        foreach (WorldParty p in WorldParty.All) partyAtLoad[p.ID] = (p.Tile.tileId, p.phase);
        int noKind = WorldParty.All.Count(p => p.kind == null);
        Case("parties-load", haveBefore && partiesBefore > 0 && WorldParty.All.Count == partiesBefore && noKind == 0, $"before={partiesBefore} after={WorldParty.All.Count} withoutKind={noKind}");
    }

    // ---- The first days
    // ----------------------------------------------------------------------------------------------------------------------------------

    private static readonly MethodInfo campSources = AccessTools.Method(typeof(Camps), "Sources");

    private static int PityDay(float rate) => rate <= 0 || Tuning.T == null ? int.MaxValue :
        (int)Math.Clamp(Math.Ceiling(Tuning.T.banditPityDay / (double)rate), 3, int.MaxValue);

    // Observe at admission, after other traffic has taken its slots. Keep watching
    // pending attempts. A far launch cannot satisfy a missed near dispatch.
    private static void SnapshotPityDay(LivingWorldComponent comp, int days)
    {
        dueNow = false;
        var s = LivingWorldMod.Settings;
        float rate = s.BanditCampFrequency;
        var t = Tuning.T;
        if (comp.campEver || !Camps.Enabled || rate <= 0 || days < PityDay(rate)) return;
        int world = Camps.ScaledCampCap(t.banditMaxWorld, rate), local = Camps.ScaledCampCap(t.banditMaxCamps, rate);
        int near = 0;
        foreach (object src in (IEnumerable)campSources.Invoke(null, new object[] { comp }))
            if ((float)AccessTools.Field(src.GetType(), "colonyDistance").GetValue(src) <= t.banditNearRadius) near++;
        bool worker = PartyBudget.CanMake(LWPartyDefOf.LW_WarBand);
        dueNow = near > 0 && Camps.CountBands() < world && Camps.CountNear() < local &&
            s.worldParties && worker && WorldParty.All.Count < s.maxParties;
        pitySnapshot = $"day={days} rate={rate} near sources={near} bands={Camps.CountBands()}/{world} near={Camps.CountNear()}/{local} " +
            $"worldParties={s.worldParties} worker={worker} slots={WorldParty.All.Count}/{s.maxParties} peaceful={PartyBudget.CanLaunchPeaceful()}";
        if (!dueNow) return;
        opportunities++;
        attemptsBefore = successfulPity + nearRefusals;
    }

    private static void EndPityDay()
    {
        if (dueNow && attemptsBefore == successfulPity + nearRefusals)
            Fail("bandits", "no due near attempt despite available source and capacity " + pitySnapshot);
        dueNow = false;
    }

    internal static bool PityLaunched(int nearLaunches, int pityDelta, bool ever) => nearLaunches == 1 && pityDelta == 1 && ever;

    private static readonly HashSet<int> travelled = new();

    private static void Hourly()
    {
        if (windowDone || leaderAtLoad.Count == 0) return;
        foreach (WorldParty party in WorldParty.All)
            if (partyAtLoad.TryGetValue(party.ID, out var old) && (party.Tile.tileId != old.tile || party.phase != old.phase))
                travelled.Add(party.ID);
        if (Find.TickManager.TicksGame - startTick < DeathWindowDays * GenDate.TicksPerDay) return;
        windowDone = true;
        LivingWorldComponent comp = LivingWorldComponent.Instance;
        List<Faction> factions = RulerFactions();
        int died = 0, noLeader = 0;
        foreach (KeyValuePair<int, int> kv in leaderAtLoad.Where(k => k.Value >= 0))
        {
            Faction f = factions.Find(x => x.loadID == kv.Key);
            if (f == null) continue; // the faction fell: not a ruler's death
            if (f.leader == null || f.leader.Dead) noLeader++;
            else if (f.leader.thingIDNumber != kv.Value) died++;
        }
        int ageDeaths = DeepTotals.RulerDeaths - rulerDeathsAtLoad;
        // A wave is more deaths than the chances give: the expected count plus three standard deviations plus one.
        float limit = expectedDeaths + 3f * Mathf.Sqrt(expectedDeaths) + 1f;
        Case("rulers-2d", died <= limit && noLeader == 0, $"rulers replaced in {DeathWindowDays} days {died} (by age {ageDeaths}), expected {expectedDeaths:F3}, wave limit {limit:F1}; factions without a living leader {noLeader}");
        int moved = 0, ended = 0;
        foreach (KeyValuePair<int, (int tile, PartyPhase phase)> kv in partyAtLoad)
        {
            WorldParty p = WorldParty.All.Find(x => x.ID == kv.Key);
            if (p == null || p.Destroyed) ended++;
            else if (p.Tile.tileId != kv.Value.tile || p.phase != kv.Value.phase) moved++;
        }
        bool travelling = travelled.Count > 0;
        Case("parties-2d", travelling, $"of {partyAtLoad.Count} parties from the old save {travelled.Count} seen moving, {moved} still away, {ended} ended, {partyAtLoad.Count - moved - ended} still at their tile");
    }

    private static void AfterReload()
    {
        reloadSeen = true;
        ThreatsAfterReload();
        string after = Snapshot();
        Case("round-trip", roundTripBefore == after, roundTripBefore == after ? $"unchanged by the save and reload: {after}" : $"before [{roundTripBefore}] after [{after}]");
    }

    /// <summary>What the save/load round trip of this build must keep, beyond WorldChecks' own snapshot: the rulers, the parties and the
    /// new state.</summary>
    private static string Snapshot()
    {
        LivingWorldComponent c = LivingWorldComponent.Instance;
        string rulers = string.Join(",", RulerFactions().OrderBy(f => f.loadID).Select(f => $"{f.loadID}:{f.leader?.thingIDNumber ?? -1}"));
        return $"cooldowns={c.lastRebellionTick}/{c.lastRenewalTick} rulers=[{rulers}] parties={WorldParty.All.Count} legends={c.legends.Count}/{c.nextLegendId} era={c.eraBand}@{c.eraSinceYear} campEver={c.campEver} campClock={c.campClockStartTick} npcVisits={c.npcVisits.Count} " +
               $"states={c.factionStates.Count} rolls={c.factionStates.Count(s => s.rulerRollTick != FactionState.Never)} dark={c.factionStates.Count(s => s.darkAgeUntilTick != FactionState.Never)}";
    }

    // ---- State sanity
    // ------------------------------------------------------------------------------------------------------------------------------------

    /// <summary>A float or double anywhere in the object's public fields (arrays and lists of them too) that is NaN or infinite.</summary>
    private static IEnumerable<string> BadNumbers(object o, string label)
    {
        foreach (FieldInfo f in o.GetType().GetFields(BindingFlags.Public | BindingFlags.Instance))
        {
            object v = f.GetValue(o);
            if (v is float x && !float.IsFinite(x)) yield return $"{label}.{f.Name}={x}";
            else if (v is double d && !double.IsFinite(d)) yield return $"{label}.{f.Name}={d}";
            else if (v is IEnumerable<float> fs && !(v is string))
            {
                int i = 0;
                foreach (float n in fs)
                {
                    if (!float.IsFinite(n)) yield return $"{label}.{f.Name}[{i}]={n}";
                    i++;
                }
            }
        }
    }

    private static void CheckStateSane(string when, LivingWorldComponent comp)
    {
        var bad = new List<string>();
        foreach (string b in BadNumbers(comp, "component")) bad.Add(b);
        int stateNull = 0, unresolved = 0;
        foreach (FactionState fs in comp.factionStates)
        {
            if (fs == null)
            {
                stateNull++;
                continue;
            }
            if (fs.faction == null) unresolved++;
            bad.AddRange(BadNumbers(fs, $"faction {fs.factionId}"));
            if (fs.townsAtWindowStart < 0 || fs.poorYears < 0) bad.Add($"faction {fs.factionId}: townsAtWindowStart={fs.townsAtWindowStart} poorYears={fs.poorYears}");
        }
        int towns = 0;
        foreach (Settlement st in Find.WorldObjects.Settlements)
        {
            CompSettlementLife s = st.GetComponent<CompSettlementLife>();
            if (s == null) continue; // the player's colony and towns that never had one
            towns++;
            bad.AddRange(BadNumbers(s, $"town {st.Label}"));
        }
        int duplicates = comp.factionStates.Where(x => x != null).GroupBy(x => x.factionId).Count(g => g.Count() > 1);
        List<string> nulls = new();
        if (comp.legends == null) nulls.Add("legends");
        if (comp.npcVisits == null) nulls.Add("npcVisits");
        if (comp.roadState == null) nulls.Add("roadState");
        if (comp.chronicle == null) nulls.Add("chronicle");
        Case($"state-sane-{when}", bad.Count == 0 && stateNull == 0 && unresolved == 0 && duplicates == 0 && nulls.Count == 0,
            $"{comp.factionStates.Count} faction states ({unresolved} unresolved, {stateNull} null, {duplicates} ids twice), {towns} towns, non-finite numbers {bad.Count}{(bad.Count > 0 ? " e.g. " + string.Join("; ", bad.Take(5)) : "")}, null lists [{string.Join(",", nulls)}]");
        // Legends, collapse and era state: empty or plausible for the days played.
        int year = LegendRecords.YearNow();
        List<LegendRecord> legends = comp.legends ?? new List<LegendRecord>();
        var ids = new HashSet<int>();
        int badRecords = legends.Count(r => r == null || !ids.Add(r.id) || r.id >= comp.nextLegendId || r.year > year + 1 || r.day > GenDate.DaysPerYear);
        int days = (Find.TickManager.TicksGame - startTick) / GenDate.TicksPerDay;
        int collapses = DeepTotals.Collapses - collapsesAtLoad, losses = DeepTotals.TechLosses - techLossesAtLoad, eras = DeepTotals.EraChanges - eraChangesAtLoad;
        int dark = comp.factionStates.Count(s => s != null && s.darkAgeUntilTick != FactionState.Never && s.darkAgeUntilTick > SimClock.Now);
        // Valid records at load (whatever an earlier release or an aged save holds); growth is bounded since the load, not the total.
        bool plausible = badRecords == 0 && (when == "load" || legends.Count - legendsAtLoad <= 10 + days * 3)
            && collapses <= 2 && eras <= 1 && dark <= 2 && comp.eraBand >= -1;
        Case($"deep-state-{when}", plausible,
            $"legends {legends.Count} (invalid {badRecords}), next id {comp.nextLegendId}, era band {comp.eraBand} since year {comp.eraSinceYear}; since load: collapses {collapses}, tech losses {losses}, era changes {eras}, factions in a dark age {dark}");
    }

    // ---- The end of the run
    // ------------------------------------------------------------------------------------------------------------------------------

    private static IEnumerable<string> AtEnd()
    {
        LivingWorldComponent comp = LivingWorldComponent.Instance;
        int days = (Find.TickManager.TicksGame - startTick) / GenDate.TicksPerDay;
        Case("window-ran", windowDone, $"the {DeathWindowDays}-day ruler and party window {(windowDone ? "ran" : "never ran: rulers-2d and parties-2d were not judged")}");
        Case("errors", AutoTest.ErrorCount == 0, $"{AutoTest.ErrorCount} errors logged from the load through {days} days (upstream, counted apart: {AutoTest.UpstreamErrorCount})");
        // Every faction that had a ruler keeps one that lives.
        List<Faction> factions = RulerFactions();
        int noLeader = 0, fell = 0;
        foreach (int id in leaderBefore.Keys)
        {
            Faction f = factions.Find(x => x.loadID == id);
            if (f == null) fell++;
            else if (f.leader == null || f.leader.Dead) noLeader++;
        }
        int living = factions.Count(f => f.leader != null && !f.leader.Dead);
        Case("rulers-end", noLeader == 0, $"rulers before {leaderBefore.Count}, now {living}; factions without a living leader {noLeader}; factions fallen meanwhile {fell}; age deaths since load {DeepTotals.RulerDeaths - rulerDeathsAtLoad}");
        CheckStateSane("end", comp);
        ThreatsAtEnd(comp);
        // Traffic: merchants and travellers launched since the load.
        int merchants = Launched(LWPartyDefOf.LW_Merchants), visitors = Launched(LWPartyDefOf.LW_Visitors), npc = NpcVisits.StatLaunched - npcLaunchedAtLoad;
        int bands = Launched(LWPartyDefOf.LW_WarBand), envoys = Launched(LWPartyDefOf.LW_Envoy), settlers = Launched(LWPartyDefOf.LW_Settlers);
        Case("traffic", merchants + npc > 0,
            $"launched in {days} days at {LivingWorldMod.Settings.worldTraffic}: merchants {merchants}, npc visits {npc} (visitor parties {visitors}), war bands {bands}, envoys {envoys}, settlers {settlers}; live {WorldParty.All.Count} of cap {LivingWorldMod.Settings.maxParties}");
        // Bandit camps. A camp needs a colony, a pirate town near it with men to spare and a tile; the pity camp is due on camp-clock day
        // banditPityDay. If that day fell in the run with men to spare, no camp is a fault (FAIL); else the reason is reported (INFO).
        int spawned = Camps.StatSpawned - campsAtLoad, pity = Camps.StatPity - pityAtLoad;
        List<Map> colonies = Find.Maps.Where(m => m.IsPlayerHome && m.Tile.Valid).ToList();
        float nearest = float.MaxValue;
        int within = 0, withSurplus = 0, pirateTowns = 0;
        foreach (FactionState fs in comp.factionStates)
        {
            if (fs?.faction == null || !Camps.Eligible(fs.faction)) continue;
            foreach (CompSettlementLife s in fs.settlements)
            {
                Settlement town = s.Settlement;
                if (town == null || !town.Spawned || colonies.Count == 0) continue;
                pirateTowns++;
                float d = colonies.Min(m => Find.WorldGrid.ApproxDistanceInTiles(m.Tile, town.Tile));
                nearest = Mathf.Min(nearest, d);
                if (d > Tuning.T.banditNearRadius) continue;
                within++;
                if (Military.HasSurplus(s, fs)) withSurplus++;
            }
        }
        int pityDay = PityDay(LivingWorldMod.Settings.BanditCampFrequency);
        bool clockStarted = comp.campClockStartTick >= 0;
        long pityTick = clockStarted ? comp.campClockStartTick + (long)pityDay * GenDate.TicksPerDay : long.MaxValue;
        bool pityInRun = clockStarted && !campEverAtLoad && pityTick + GenDate.TicksPerDay <= Find.TickManager.TicksGame;
        string facts = $"camps spawned in {days} days {spawned} (pity {pity}), live now {Camps.Live}, launches refused for no tile {noTileLaunches}, arrived with no tile {Camps.StatNoTile}, camp clock started at tick {comp.campClockStartTick} (day {(clockStarted ? comp.campClockStartTick / GenDate.TicksPerDay : -1)}), " +
                       $"pity day {pityDay} (tick {(clockStarted ? pityTick.ToString() : "-")}, now {Find.TickManager.TicksGame}), campEver at load {campEverAtLoad} now {comp.campEver}, camp-eligible factions {Find.FactionManager.AllFactionsListForReading.Count(Camps.Eligible)}; " +
                       $"colonies standing {colonies.Count}, pirate towns {pirateTowns}, nearest {(nearest == float.MaxValue ? "-" : nearest.ToString("F0"))} tiles from a colony, within {Tuning.T?.banditNearRadius} tiles {within} (with men to spare {withSurplus})";
        facts += $"; {pitySnapshot ?? "no pity-day snapshot"}";
        Info("camp-traffic", facts);
        bool controlled = AutoTest.LoadSaveName == "dlc-220d" && LivingWorldMod.Settings.BanditCampFrequency == 1 &&
            Camps.Enabled && LivingWorldMod.Settings.worldParties && LivingWorldMod.Settings.maxParties > 0 && !campEverAtLoad;
        if (controlled || successfulPity != 0 || pity != 0)
            Case("bandits", PityLaunched(successfulPity, pity, comp.campEver), $"due near launches={successfulPity} opportunities={opportunities} {facts}");
        else
        {
            string why = !Camps.Enabled ? "disabled" :
                campEverAtLoad ? "already had a near camp" : !clockStarted ? "clock not started" :
                !pityInRun ? "not due" : nearRefusals > 0 ? "no tile" : comp.campEver ? "ordinary near launch" : "source or capacity unavailable";
            Info("bandits", $"{why}, near refusals={nearRefusals}, opportunities={opportunities}");
        }
        Case("reload-seen", reloadSeen || days < AutoTest.Days / 2, $"the halfway save and reload {(reloadSeen ? "ran" : "did not run")}");
        LWLog.Message($"[LivingWorld:upgrade] summary save={AutoTest.LoadSaveName} days={days} errors={AutoTest.ErrorCount} rulersBefore={leaderBefore.Count} rulersAtLoad={leaderAtLoad.Count(k => k.Value >= 0)} rulersEnd={living} " +
            $"rulerDeathsWindow={DeepTotals.RulerDeaths - rulerDeathsAtLoad} merchants={merchants} npcVisits={npc} camps={spawned} pity={pity} noTile={noTileLaunches} partiesBefore={partiesBefore} partiesEnd={WorldParty.All.Count} problems={problems.Count}");
        return problems;
    }

    private static int Launched(PartyKindDef kind) =>
        kind != null && WorldParty.StatLaunchedBy.TryGetValue(kind.defName, out int n) ? n - (launchedAtLoad != null && launchedAtLoad.TryGetValue(kind.defName, out int at) ? at : 0) : 0;
}
