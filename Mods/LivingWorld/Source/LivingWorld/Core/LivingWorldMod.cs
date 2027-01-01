using HarmonyLib;
using System.Collections.Generic;
using System.Linq;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;

namespace LivingWorld
{
    public enum LetterPolicy : byte { Off, Digest, All }

    /// <summary>How busy the peaceful roads are: a factor on the merchants' and NPC travellers' launch chances (<see cref="PartyBudget.TrafficFactor"/>).</summary>
    public enum WorldTraffic : byte { Quiet, Normal, Busy, Bustling }

    /// <summary>What the world adds to the storyteller's raids. <see cref="AsVanilla"/>: nothing; its raids still come from real towns. <see cref="Standard"/>: reprisals and rescues
    /// (<see cref="Revenge"/>), tribute demands (<see cref="Demands"/>), better weapons (<see cref="RaidGear"/>), a dread warlord's extra points and a sworn ruler's stubborn raiders.</summary>
    public enum WorldDanger : byte { AsVanilla, Standard }

    /// <summary>What the world map overlay shows (one at a time). Saved as an int, so the order is a format: append only.</summary>
    public enum WorldOverlayMode : byte { Off, Borders, WarFronts, Trade, Prosperity, Shortage, Faiths, Movement = 7 }

    /// <summary>
    /// How much extra the world map draws beyond the groups and their known destinations. Display only: news, counts
    /// and the simulation never change with it. Saved as an int, so the order is a format: append only.
    /// </summary>
    public enum MapDetailLevel : byte { Current, Quiet, ColonyFocused }

    /// <summary>
    /// Which pair of marks the world map puts on a group. Saved as an int, so the order is a format: append only.
    /// Badges is the default and what a config without the key reads (see <see cref="MigrateRelationMarks"/>).
    /// </summary>
    public enum RelationMarkStyle : byte { Badges, Signs, Underlines, Off }

    /// <summary>How much of the pre-landing history the world map shows while it generates (off / light / full,
    /// default light). Saved as an int, so the order is a format: append only.</summary>
    public enum HistoryTimeLapseMode : byte { Off, Light, Full }

    public class LivingWorldSettings : ModSettings
    {
        // Subsystems
        public bool simulateEconomy = true;
        public bool simulateDiplomacy = true;
        public bool simulateWarfare = true;
        public bool allowConquest = true;
        public bool allowExpansion = true;
        /// <summary>Default for new worlds. An old settings file without the key still reads false.</summary>
        public bool frontierExpeditions = true;
        /// <summary>frontierExpeditions is on because this version starts so, not because the player chose it: worlds from before the switch stay off then. An old settings file has no such key, for in it the switch is on only by choice.</summary>
        internal bool frontierByDefault = true;
        /// <summary>Factions advance in know-how (Factions/KnowHow.cs). Off freezes them: the ages already learned stay in effect, none is gained.</summary>
        public bool factionsLearn = true;
        /// <summary>After winning an assault the colony may hold the town as a free town instead of razing it (Story/Tributaries.cs).</summary>
        public bool tributaries = true;
        /// <summary>The colony may pay a faction to send a war band against a town of a common enemy (Story/HiredBands.cs); needs diplomacy, parties and warfare too.</summary>
        public bool hireWarBands = true;
        /// <summary>Weapons (and medicine) the colony sells or gives a town whose faction is at war strengthen its defence and anger its enemies (Economy/ArmsTrade.cs).</summary>
        public bool armsTrade = true;
        /// <summary>Hard drugs the colony sells or gives a town hook some of its people, who work less until they recover (Economy/DrugTrade.cs); needs the economy too.</summary>
        public bool drugEpidemics = true;
        public bool silentTowns = true;
        public bool anomalyTowns = true;
        public bool townPatients = true;
        /// <summary>A war band camps before a village or bigger for a day or two before it storms, the colony is told of marches on friends, and a caravan can attack the camp (Parties/Sieges.cs).</summary>
        public bool sieges = true;
        /// <summary>Bandits from a pirate town camp on a tile near a colony or a road, stop a travelling merchant party that enters it, and can be attacked by a caravan (Parties/Camps.cs).
        /// Multiplier for new camp launches and admission limits; at zero there are no camps, and those standing go home.</summary>
        public float banditCampFrequency = 1f;
        /// <summary>Manhunting animals, insects and mechanoids attack towns: some hours of warning, some of fight, and a lost fight costs people, garrison and goods (Systems/TownThreats.cs).</summary>
        public bool townThreats = true;
        /// <summary>How often they come: 0.5 to 4 times as often, 1 = the numbers of the tuning (<see cref="TownThreatFrequency"/>).</summary>
        public float townThreatFrequency = 1f;
        /// <summary>A faction that lost towns it founded has a claim on them: relations with the holder sour, rulers vow to take them back, wars are declared for their return, and war bands prefer those towns (Factions/Claims.cs).</summary>
        public bool reclaimWars = true;
        public bool worldParties = true;
        public bool raidsAsWarBands = true;
        /// <summary>Military aid (the comms console, the storyteller's reinforcements) comes from a real town of the ally (Incidents/MilitaryAid.cs).</summary>
        public bool aidFromTowns = true;
        /// <summary>Request trader lets the colony pick the town that sends the caravan, which walks from there (Incidents/RequestedTraders.cs).</summary>
        public bool requestedCaravansWalk = true;
        /// <summary>Merchants or visitors who reach the colony while a group of their enemies is on the map wait outside for up to a day, or go home when sent away (Incidents/ArrivalHolds.cs).</summary>
        public bool arrivalHolds = true;
        public bool marketPrices = true;
        public bool figures = true;
        /// <summary>Vanilla special trade requests come mostly from towns that are short of something and ask for it; filling one restocks the town and raises the colony's fame there (Incidents/TradeRequests.cs).</summary>
        public bool questsReadWorld = true;
        /// <summary>A merchant who visits the colony can be asked to bring goods from their town's spare stores on a later visit, paid on arrival (People/PurchaseOrders.cs).</summary>
        public bool purchaseOrders = true;
        public bool borders = true;
        public bool roads = true;
        /// <summary>Towns near the colony that trade a lot but cannot build a road may pay it to build one (Systems/RoadContracts.cs); needs roads and the economy.</summary>
        public bool roadContracts = true;
        /// <summary>Maps of NPC towns are generated from the town's state (Settlements/TownMaps.cs).</summary>
        public bool townMaps = true;
        /// <summary>Freed captives living in a hostile town thin its defence when the colony attacks it; colonists feel the attack on their home or their parent's town (People/FriendsInside.cs).</summary>
        public bool friendsInside = true;
        /// <summary>A warlord, ruler or ruler's close kin held in the colony's cells keeps their town's war bands away (they come from its other towns), renews the ransom offer, offers peace and brings a rescue band in time (Story/Hostages.cs).</summary>
        public bool hostages = true;
        /// <summary>A colonist can be sent to teach at a friendly town that knows less, or to learn at one that knows more; a colonist whose home town is attacked may ask to go and defend it (Story/Abroad.cs).</summary>
        public bool abroad = true;
        /// <summary>A faction at war may put a price on a named warlord of its enemy who threatens the colony, and a town's warlord rides out with one of its war bands at a time (Story/Bounties.cs, People/Riders.cs).</summary>
        public bool bounties = true;
        /// <summary>When a person of another faction you know by name dies and leaves a body, their people ask for it: a caravan can carry it home (Story/WarDead.cs).</summary>
        public bool warDead = true;
        /// <summary>Faiths spread between towns and shape relations (Ideology only; Factions/Faiths.cs).</summary>
        public bool faiths = true;
        /// <summary>People the colony converted carry its ideoligion home (needs <see cref="faiths"/>; Factions/FaithSpread.cs).</summary>
        public bool faithSpread = true;
        /// <summary>Every town keeps a mix of xenotypes that its group generation uses (Biotech only; Settlements/Peoples.cs).</summary>
        public bool xenotypes = true;
        /// <summary>Polluted land recovers slowly by itself (Biotech only; Systems/LandRecovery.cs). Nothing is saved but this.</summary>
        public bool landRecovers = true;
        /// <summary>Standard for a file without the key: that is what every game had before 0.12, whatever else was switched off.</summary>
        public WorldDanger worldDanger = WorldDanger.Standard;
        internal bool AddsDanger => worldDanger == WorldDanger.Standard;
        // Presentation
        public LetterPolicy letterPolicy = LetterPolicy.Digest;
        public int digestDays = 5;
        public bool showBorders = true;
        /// <summary>The overlay mode as saved ("overlayMode"): -1 on load means the file predates it (see <see cref="MigrateOverlayMode"/>).</summary>
        public int overlayModeRaw = (int)WorldOverlayMode.Borders;
        /// <summary>The commodity the shortage overlay shows, by defName ("" or an unknown one: any).</summary>
        public string overlayCommodity = "";
        /// <summary>The map detail preset as saved ("mapDetail"): -1 means the file predates it (see <see cref="MigrateMapDetail"/>).</summary>
        public int mapDetailRaw = (int)MapDetailLevel.Current;
        /// <summary>The relation-mark style as saved ("relationMarks"): -1 means the file predates it (see <see cref="MigrateRelationMarks"/>).</summary>
        public int relationMarksRaw = (int)RelationMarkStyle.Badges;
        /// <summary>The style the world-map button restores when it cycles back on: the last style that was not Off.</summary>
        public int relationMarksLastRaw = (int)RelationMarkStyle.Badges;
        // Where the world-map overlay legends sit. Additive keys; a config without them reads the defaults (0). The
        // offsets are from each legend's default anchor; the movement legend's size is 0 = auto. Display only.
        /// <summary>The movement legend's drag offset from its default anchor ("legendDX"/"legendDY").</summary>
        public float legendDX, legendDY;
        /// <summary>The movement legend's player-set size ("legendW"/"legendH"); 0 = auto.</summary>
        public int legendW, legendH;
        /// <summary>The swatch box's drag offset from its default anchor ("boxDX"/"boxDY").</summary>
        public float boxDX, boxDY;
        // Experimental followup displays gate only player-facing reads; recording keeps running either way.
        // Robbery and road history are off by default; visitor thanks is on by default and has the same display-only gate.
        /// <summary>Robbery reports on followed towns (Story/Follows.cs: the Region page's robbery lines).</summary>
        public bool showRobberyReports;
        /// <summary>Dated road history rows (Systems/RoadHistory.cs: the settlement tab's delivered-vs-arrivals lines).</summary>
        public bool showRoadHistory;
        /// <summary>Visitor thanks for colony good deeds at home (People/VisitorStories.cs: the inspect pane's return mention).</summary>
        public bool showVisitorRecalls = true;
        // Scale
        /// <summary>Long enough for a second ruler, a lost war with a name and a fallen people, and generated in a few seconds.</summary>
        public const int DefaultHistoryYears = 30;
        public int historyYears = DefaultHistoryYears;
        /// <summary>Run the history while the landing site is chosen, so the player picks knowing the generated world.</summary>
        public bool historyBeforeLanding = true;
        /// <summary>The pre-landing time-lapse as saved: a config without the key reads Light.</summary>
        public int historyTimeLapseRaw = (int)HistoryTimeLapseMode.Light;
        /// <summary>Years between map redraws while Light runs.</summary>
        public int historyTimeLapseYears = 5;
        /// <summary>Show the measured estimated time remaining while the history generates (both flows).</summary>
        public bool historyEta = true;
        public int maxParties = 40;
        /// <summary>Peaceful traffic: merchants and NPC travellers launch ×0.5 / ×1 / ×2 / ×3 as often (war bands, envoys, settlers and tribute are not scaled). Busy is the default, also for configs without the key.</summary>
        public WorldTraffic worldTraffic = WorldTraffic.Busy;
        /// <summary>Towns send travellers and pilgrims to friendly towns nearby (Parties/NpcVisits.cs).</summary>
        public bool npcVisitors = true;
        public float pace = 1f;
        // Travel
        public float warBandMaxHours = 48f;
        public float merchantMaxHours = 48f;
        // Diagnostics
        public bool perfLog;
        public bool runtimeCompatProbe;

        /// <summary>The overlay mode, clamped to the enum.</summary>
        public WorldOverlayMode overlayMode
        {
            get => (WorldOverlayMode)Mathf.Clamp(overlayModeRaw, 0, (int)WorldOverlayMode.Movement);
            set => overlayModeRaw = (int)value;
        }

        /// <summary>The map detail preset, clamped to the enum.</summary>
        public MapDetailLevel mapDetail
        {
            get => (MapDetailLevel)Mathf.Clamp(mapDetailRaw, 0, (int)MapDetailLevel.ColonyFocused);
            set => mapDetailRaw = (int)value;
        }

        /// <summary>The relation-mark style, clamped to the enum.</summary>
        public RelationMarkStyle relationMarks
        {
            get => (RelationMarkStyle)Mathf.Clamp(relationMarksRaw, 0, (int)RelationMarkStyle.Off);
            set => relationMarksRaw = (int)value;
        }

        /// <summary>The pre-landing time-lapse mode, clamped to the enum.</summary>
        public HistoryTimeLapseMode historyTimeLapse
        {
            get => (HistoryTimeLapseMode)Mathf.Clamp(historyTimeLapseRaw, 0, (int)HistoryTimeLapseMode.Full);
            set => historyTimeLapseRaw = (int)value;
        }

        /// <summary>The time-lapse row: cycles the three modes in the append-only enum order.</summary>
        internal void CycleHistoryTimeLapse() => historyTimeLapse = (HistoryTimeLapseMode)(((int)historyTimeLapse + 1) % 3);

        /// <summary>The style the world button restores: the stored last style when it is a real one, else Badges.</summary>
        public RelationMarkStyle relationMarksLast
        {
            get => (RelationMarkStyle)Mathf.Clamp(relationMarksLastRaw, 0, (int)RelationMarkStyle.Underlines);
            set => relationMarksLastRaw = (int)value;
        }

        /// <summary>The one-click world button: Off goes back to the last style, any style goes to Off (and is remembered).</summary>
        internal void ToggleRelationMarks()
        {
            if (relationMarks == RelationMarkStyle.Off) relationMarks = relationMarksLast;
            else { relationMarksLast = relationMarks; relationMarks = RelationMarkStyle.Off; }
        }

        /// <summary>Cycles the four styles in the append-only enum order; leaving a style for Off remembers it,
        /// like the one-click button does.</summary>
        internal void CycleRelationMarks()
        {
            RelationMarkStyle next = (RelationMarkStyle)(((int)relationMarks + 1) % 4);
            if (next == RelationMarkStyle.Off && relationMarks != RelationMarkStyle.Off) relationMarksLast = relationMarks;
            relationMarks = next;
        }

        /// <summary>The menu's pick: the same stored values as the cycle; leaving a style for Off remembers it,
        /// like the one-click button does.</summary>
        internal void ChooseRelationMarks(RelationMarkStyle style)
        {
            if (style == RelationMarkStyle.Off && relationMarks != RelationMarkStyle.Off) relationMarksLast = relationMarks;
            relationMarks = style;
        }

        /// <summary>The reset: the detail back to today's look. Appearance only — no simulation setting is touched.</summary>
        internal void ResetMapDetail() => mapDetail = MapDetailLevel.Current;

        /// <summary>A non-finite or negative saved placement reads as the default (today's placement).</summary>
        internal void NormalizeLegendPlacement()
        {
            if (!float.IsFinite(legendDX)) legendDX = 0f;
            if (!float.IsFinite(legendDY)) legendDY = 0f;
            if (!float.IsFinite(boxDX)) boxDX = 0f;
            if (!float.IsFinite(boxDY)) boxDY = 0f;
            legendW = Mathf.Max(0, legendW);
            legendH = Mathf.Max(0, legendH);
        }

        /// <summary>True when any placement key differs from the default (today's placement): the reset button shows.</summary>
        internal bool LegendMoved => legendDX != 0f || legendDY != 0f || legendW != 0 || legendH != 0 || boxDX != 0f || boxDY != 0f;

        /// <summary>The reset: every legend back to today's placement. Appearance only — nothing else is touched.</summary>
        internal void ResetLegendPlacement()
        {
            legendDX = legendDY = boxDX = boxDY = 0f;
            legendW = legendH = 0;
        }

        /// <summary>A settings file from before the overlay modes has no mode (-1): the old checkbox decides. A value outside the enum is treated the same.</summary>
        internal static int MigrateOverlayMode(int raw, bool showBorders) =>
            raw >= 0 && raw <= (int)WorldOverlayMode.Movement ? raw : (int)(showBorders ? WorldOverlayMode.Borders : WorldOverlayMode.Off);

        /// <summary>A settings file from before the map detail has none (-1), or one outside the enum: today's look (Current).</summary>
        internal static int MigrateMapDetail(int raw) => raw >= 0 && raw <= (int)MapDetailLevel.ColonyFocused ? raw : (int)MapDetailLevel.Current;

        /// <summary>A settings file from before the relation marks has none (-1), or one outside the enum: Badges, the default style.</summary>
        internal static int MigrateRelationMarks(int raw) =>
            raw >= 0 && raw <= (int)RelationMarkStyle.Off ? raw : (int)RelationMarkStyle.Badges;

        internal const float BanditCampFrequencyMax = 3f;
        internal float BanditCampFrequency => NormalizeBanditCampFrequency(banditCampFrequency);

        internal static float NormalizeBanditCampFrequency(float value)
        {
            if (!float.IsFinite(value)) return 1f;
            float clamped = Mathf.Clamp(value, 0f, BanditCampFrequencyMax);
            if (clamped == 0f) return 0f; // Canonicalize signed zero before formatting the label.
            return System.MathF.Round(clamped * 4f, System.MidpointRounding.ToEven) / 4f;
        }

        internal const float TownThreatFrequencyMin = 0.5f, TownThreatFrequencyMax = 4f;
        internal float TownThreatFrequency => NormalizeTownThreatFrequency(townThreatFrequency);

        /// <summary>In steps of a half.</summary>
        internal static float NormalizeTownThreatFrequency(float value) =>
            float.IsFinite(value) ? System.MathF.Round(Mathf.Clamp(value, TownThreatFrequencyMin, TownThreatFrequencyMax) * 2f, System.MidpointRounding.ToEven) / 2f : 1f;

        internal void ChooseFrontier(bool on)
        {
            if (on == frontierExpeditions) return;
            frontierExpeditions = on;
            frontierByDefault = false;
        }

        public override void ExposeData()
        {
            Scribe_Values.Look(ref simulateEconomy, "simulateEconomy", true);
            Scribe_Values.Look(ref simulateDiplomacy, "simulateDiplomacy", true);
            Scribe_Values.Look(ref simulateWarfare, "simulateWarfare", true);
            Scribe_Values.Look(ref allowConquest, "allowConquest", true);
            Scribe_Values.Look(ref allowExpansion, "allowExpansion", true);
            Scribe_Values.Look(ref frontierExpeditions, "frontierExpeditions", false);
            Scribe_Values.Look(ref frontierByDefault, "frontierByDefault", false);
            Scribe_Values.Look(ref factionsLearn, "factionsLearn", true);
            Scribe_Values.Look(ref tributaries, "tributaries", true);
            Scribe_Values.Look(ref hireWarBands, "hireWarBands", true);
            Scribe_Values.Look(ref armsTrade, "armsTrade", true);
            Scribe_Values.Look(ref drugEpidemics, "drugEpidemics", true);
            Scribe_Values.Look(ref silentTowns, "silentTowns", true);
            Scribe_Values.Look(ref anomalyTowns, "anomalyTowns", true);
            Scribe_Values.Look(ref townPatients, "townPatients", true);
            Scribe_Values.Look(ref sieges, "sieges", true);
            Scribe_Values.Look(ref townThreats, "townThreats", true);
            Scribe_Values.Look(ref townThreatFrequency, "townThreatFrequency", 1f);
            Scribe_Values.Look(ref reclaimWars, "reclaimWars", true);
            Scribe_Values.Look(ref worldParties, "worldParties", true);
            Scribe_Values.Look(ref raidsAsWarBands, "raidsAsWarBands", true);
            Scribe_Values.Look(ref aidFromTowns, "aidFromTowns", true);
            Scribe_Values.Look(ref requestedCaravansWalk, "requestedCaravansWalk", true);
            Scribe_Values.Look(ref arrivalHolds, "arrivalHolds", true);
            Scribe_Values.Look(ref marketPrices, "marketPrices", true);
            Scribe_Values.Look(ref figures, "figures", true);
            Scribe_Values.Look(ref questsReadWorld, "questsReadWorld", true);
            Scribe_Values.Look(ref purchaseOrders, "purchaseOrders", true);
            Scribe_Values.Look(ref borders, "borders", true);
            Scribe_Values.Look(ref roads, "roads", true);
            Scribe_Values.Look(ref roadContracts, "roadContracts", true);
            Scribe_Values.Look(ref townMaps, "townMaps", true);
            Scribe_Values.Look(ref friendsInside, "friendsInside", true);
            Scribe_Values.Look(ref hostages, "hostages", true);
            Scribe_Values.Look(ref abroad, "abroad", true);
            Scribe_Values.Look(ref bounties, "bounties", true);
            Scribe_Values.Look(ref warDead, "warDead", true);
            Scribe_Values.Look(ref worldDanger, "worldDanger", WorldDanger.Standard);
            Scribe_Values.Look(ref faiths, "faiths", true);
            Scribe_Values.Look(ref faithSpread, "faithSpread", true);
            Scribe_Values.Look(ref xenotypes, "xenotypes", true);
            Scribe_Values.Look(ref landRecovers, "landRecovers", true);
            Scribe_Values.Look(ref letterPolicy, "letterPolicy", LetterPolicy.Digest);
            Scribe_Values.Look(ref digestDays, "digestDays", 5);
            // Kept in step for older builds. Scribe_Values writes it only when false: an older build reads a missing one as true.
            if (Scribe.mode == LoadSaveMode.Saving)
            {
                overlayModeRaw = (int)overlayMode;
                showBorders = overlayMode != WorldOverlayMode.Off;
            }
            Scribe_Values.Look(ref showBorders, "showBorders", true);
            Scribe_Values.Look(ref overlayModeRaw, "overlayMode", -1, forceSave: true);
            Scribe_Values.Look(ref overlayCommodity, "overlayCommodity", "");
            if (Scribe.mode == LoadSaveMode.LoadingVars) overlayModeRaw = MigrateOverlayMode(overlayModeRaw, showBorders);
            Scribe_Values.Look(ref mapDetailRaw, "mapDetail", -1, forceSave: true);
            if (Scribe.mode == LoadSaveMode.LoadingVars) mapDetailRaw = MigrateMapDetail(mapDetailRaw);
            Scribe_Values.Look(ref relationMarksRaw, "relationMarks", -1, forceSave: true);
            Scribe_Values.Look(ref relationMarksLastRaw, "relationMarksLast", -1, forceSave: true);
            if (Scribe.mode == LoadSaveMode.LoadingVars)
            {
                relationMarksRaw = MigrateRelationMarks(relationMarksRaw);
                relationMarksLastRaw = MigrateRelationMarks(relationMarksLastRaw);
            }
            Scribe_Values.Look(ref legendDX, "legendDX", 0f);
            Scribe_Values.Look(ref legendDY, "legendDY", 0f);
            Scribe_Values.Look(ref legendW, "legendW", 0);
            Scribe_Values.Look(ref legendH, "legendH", 0);
            Scribe_Values.Look(ref boxDX, "boxDX", 0f);
            Scribe_Values.Look(ref boxDY, "boxDY", 0f);
            if (Scribe.mode == LoadSaveMode.LoadingVars) NormalizeLegendPlacement();
            Scribe_Values.Look(ref showRobberyReports, "showRobberyReports", false);
            Scribe_Values.Look(ref showRoadHistory, "showRoadHistory", false);
            Scribe_Values.Look(ref showVisitorRecalls, "showVisitorRecalls", true);
            Scribe_Values.Look(ref historyYears, "historyYears", DefaultHistoryYears);
            if (Scribe.mode == LoadSaveMode.LoadingVars) historyYears = Mathf.Clamp(historyYears, 0, WorldHistory.MaxYears);
            Scribe_Values.Look(ref historyBeforeLanding, "historyBeforeLanding", true);
            Scribe_Values.Look(ref historyTimeLapseRaw, "historyTimeLapse", (int)HistoryTimeLapseMode.Light, forceSave: true);
            Scribe_Values.Look(ref historyTimeLapseYears, "historyTimeLapseYears", 5);
            if (Scribe.mode == LoadSaveMode.LoadingVars) historyTimeLapseYears = Mathf.Clamp(historyTimeLapseYears, 1, 50);
            Scribe_Values.Look(ref historyEta, "historyEta", true);
            Scribe_Values.Look(ref maxParties, "maxParties", 40);
            Scribe_Values.Look(ref worldTraffic, "worldTraffic", WorldTraffic.Busy);
            Scribe_Values.Look(ref npcVisitors, "npcVisitors", true);
            Scribe_Values.Look(ref pace, "pace", 1f);
            Scribe_Values.Look(ref warBandMaxHours, "warBandMaxHours", 48f);
            Scribe_Values.Look(ref merchantMaxHours, "merchantMaxHours", 48f);
            Scribe_Values.Look(ref perfLog, "perfLog");
            Scribe_Values.Look(ref runtimeCompatProbe, "runtimeCompatProbe");
            Scribe_Values.Look(ref banditCampFrequency, "banditCampFrequency", 1f);
            if (Scribe.mode == LoadSaveMode.LoadingVars)
            {
                // Up to 0.11 the camps had a switch of their own beside the slider: switched off is 0 now.
                bool camps = true;
                Scribe_Values.Look(ref camps, "banditCamps", true);
                banditCampFrequency = camps ? NormalizeBanditCampFrequency(banditCampFrequency) : 0f;
                townThreatFrequency = NormalizeTownThreatFrequency(townThreatFrequency);
            }
        }
    }

    public class LivingWorldMod : Mod
    {
        private static LivingWorldSettings stored;

        /// <summary>Everything switched off: what a save prepared for removing the mod runs with.</summary>
        private static readonly LivingWorldSettings Off = new LivingWorldSettings
        {
            simulateEconomy = false, simulateDiplomacy = false, simulateWarfare = false, allowConquest = false, allowExpansion = false, frontierExpeditions = false, factionsLearn = false, tributaries = false, hireWarBands = false, armsTrade = false, drugEpidemics = false, silentTowns = false, anomalyTowns = false, townPatients = false, sieges = false, banditCampFrequency = 0f, townThreats = false, reclaimWars = false,
            worldParties = false, raidsAsWarBands = false, aidFromTowns = false, requestedCaravansWalk = false, arrivalHolds = false, marketPrices = false, figures = false, questsReadWorld = false, purchaseOrders = false, borders = false, roads = false, roadContracts = false, townMaps = false, faiths = false, faithSpread = false, xenotypes = false, landRecovers = false, friendsInside = false, hostages = false, abroad = false, bounties = false, warDead = false, npcVisitors = false, showBorders = false, letterPolicy = LetterPolicy.Off,
            showVisitorRecalls = false, worldDanger = WorldDanger.AsVanilla,
            overlayModeRaw = (int)WorldOverlayMode.Off,
            relationMarksRaw = (int)RelationMarkStyle.Off,
            historyBeforeLanding = false, historyEta = false, historyTimeLapseRaw = (int)HistoryTimeLapseMode.Off, historyTimeLapseYears = 5,
        };

        /// <summary>The player's own settings (write through this; <see cref="Settings"/> may be the shared all-off set).</summary>
        public static LivingWorldSettings Stored => stored;

        /// <summary>The cap slider covers 0-300 on a fixed-width bar: above 60 it moves in steps of 5 (40, the default, stays reachable).</summary>
        internal static int RoundPartyCap(int v) => v <= 60 ? v : Mathf.Min(CapSliderMax, (int)Mathf.Round(v / 5f) * 5);

        internal const int CapSliderMax = 300;

        /// <summary>The numeric entry for the cap accepts up to this (a typo stopper); above <see cref="CapSliderMax"/> it is experimental. A saved value is read as it is, never clamped.</summary>
        internal const int CapEntryMax = 5000;

        private static string capBuffer;

        /// <summary>The settings search query: null or empty shows every row; dropped when the dialog closes.</summary>
        private string settingsSearch;

        /// <summary>The cap after the slider was drawn at <c>min(cap, CapSliderMax)</c> and returned <paramref name="dragged"/>: unchanged unless the player moved it (a typed 450 stays 450 on a redraw).</summary>
        internal static int CapAfterSlider(int cap, int dragged) => dragged == Mathf.Min(cap, CapSliderMax) ? cap : RoundPartyCap(dragged);

        private string historyBuffer;
        private string lapseYearsBuffer;
        private bool? historyDevMode;
        private int historyLastValue;

        /// <summary>The history years after the slider was drawn at <c>min(stored, modeCap)</c> and returned <paramref name="dragged"/> (modeCap = <see cref="WorldHistory.NormalHistoryYears"/>, or <see cref="WorldHistory.MaxYears"/> in developer mode): a dormant stored value above the mode cap is preserved while the bar sits still, and a move replaces it (clamped to the mode range).</summary>
        internal static int HistoryAfterSlider(int stored, int dragged, bool devMode)
        {
            int modeCap = devMode ? WorldHistory.MaxYears : WorldHistory.NormalHistoryYears;
            return dragged == Mathf.Min(stored, modeCap) ? stored : Mathf.Clamp(dragged, 0, modeCap);
        }

        /// <summary>
        /// The settings in effect: the player's, unless the current save was prepared for removing the mod. Holds from
        /// the moment a world is loaded or played; the component must belong to the current world.
        /// </summary>
        public static LivingWorldSettings Settings => GameplayDisabled ? Off : stored;

        private static bool GameplayDisabled =>
            Current.ProgramState != ProgramState.Entry && LivingWorldComponent.Instance is { } c && c.world == Find.World && (c.preparedForRemoval || c.historyFailed || !c.CanAllocate);

        public LivingWorldMod(ModContentPack content) : base(content)
        {
            stored = GetSettings<LivingWorldSettings>();
        }

        public override string SettingsCategory() => "Living World";

        /// <summary>Starts the performance log (from the setting at startup, or when ticked in the settings).</summary>
        public static void StartPerfLog()
        {
            PerfLog.Enable(PerfLog.DefaultTargets, toFile: true, warnMissing: false);
            MessageLines.Send("LW_Settings_PerfLogStarted".Translate(PerfLog.FilePath), MessageTypeDefOf.NeutralEvent, historical: false);
        }

        internal static int RemovalRevision { get; private set; }
        internal static bool PreparingForRemoval { get; private set; }

        private sealed class RemovalScope : System.IDisposable
        {
            public RemovalScope()
            {
                PreparingForRemoval = true;
                RemovalRevision++;
            }

            public void Dispose() => PreparingForRemoval = false;
        }

        private static void PreparationFailed(string reason) =>
            MessageLines.Send(reason + "\n" + "LW_Settings_TransfersFinal".Translate(), MessageTypeDefOf.RejectInput, historical: false);

        private static bool StopPreparation(WorldParty p)
        {
            TaggedString reason = p?.PaidTribute == true ? "LW_Audit_TributePending".Translate()
                : p?.CarryingBody == true ? "LW_Audit_BodyPending".Translate()
                : (p == null || p.BlocksPreparation && p.kind?.UsableWorker == true)
                ? "LW_Audit_Unresolved".Translate()
                : p.kind?.UsableWorker != true ? "LW_Audit_Missing".Translate()
                : p.silver > 0 ? "LW_Audit_Held".Translate(p.ID.Named("PARTY"), p.silver.Named("SILVER"))
                : "LW_Audit_Unresolved".Translate();
            PreparationFailed(p == null ? reason : "LW_Audit_Blocked".Translate(p.ID.Named("PARTY"), reason.Named("REASON")));
            return false;
        }

        // All possibly failing handoffs precede cancellation of unrelated contracts, lords and letters.
        private static bool TrySettleEnvoys()
        {
            var comp = LivingWorldComponent.Instance;
            bool Known(int id) => id >= 0 && comp.ExistingStateFor(comp.FactionById(id)) is { } fs && fs.factionId == id;
            if (comp.figures.Any(f => f.commissionDef != null && f.commissionPrice > 0 && !Known(f.factionId))
                || comp.bounties.Any(b => b.reward > 0 && !Known(b.posterId))) return StopPreparation(null);

            var parties = Find.WorldObjects.AllWorldObjects.OfType<WorldParty>().ToArray();
            foreach (var p in parties)
                if (p.PaidTribute || p.CarryingBody && p.PlayerHome() == null || p.BlocksPreparation || p.PlayerEnvoy && p.silver > 0 && !p.HasReceiver)
                    return StopPreparation(p);
            foreach (var p in parties)
            {
                if (p.Destroyed) continue;
                try
                {
                    if (p.PlayerEnvoy && p.silver > 0)
                    {
                        p.MarkReturning();
                        HiredBands.CloseForPreparation(p);
                        if (!p.TrySettleBalance(out _)) return StopPreparation(p);
                    }
                    if (p.NeedsRecovery)
                    {
                        p.MarkReturning();
                        p.RecoverPassengers(p.PlayerHome());
                        if (!p.Destroyed) return StopPreparation(p);
                    }
                }
                catch (System.Exception ex)
                {
                    LWLog.Warning($"Preparation interrupted at party {p.ID}: {ex}");
                    return StopPreparation(p);
                }
            }
            return CheckRecovered(allowCouriers: true);
        }

        private static bool CheckRecovered(bool allowCouriers = false)
        {
            foreach (var p in Find.WorldObjects.AllWorldObjects.OfType<WorldParty>())
                if (p.PaidTribute || p.BlocksPreparation || p.NeedsRecovery || p.PlayerEnvoy && p.silver > 0
                    || !allowCouriers && p.courier != null) return StopPreparation(p);
            return true;
        }

        /// <summary>
        /// Leaves a save that loads cleanly without the mod: our world parties and letters are removed and this save
        /// runs with every subsystem off; settlement data lives in fields the game ignores without the mod.
        /// </summary>
        public static void PrepareForRemoval()
        {
            if (PreparingForRemoval) return;
            if (LivingWorldComponent.Instance is { } comp) Taken.SettleReturns(comp); // after this nobody takes who is home off the captors' list
            if (Taken.PendingReturn(LivingWorldComponent.Instance, out int ticksLeft, out System.Collections.Generic.List<Pawn> notHome) is Pawn waiting)
            {
                MessageLines.Send("LW_Taken_RemovalPending".Translate(waiting.Named("PAWN"), OpenMatters.Left(ticksLeft).Named("TIME")).Resolve(), MessageTypeDefOf.RejectInput, historical: false);
                return;
            }
            if (HelpMaps.OpenTown(LivingWorldComponent.Instance) is Settlement helped)
            {
                MessageLines.Send("LW_Help_RemovalPending".Translate(helped.Label.Named("TOWN")).Resolve(), MessageTypeDefOf.RejectInput, historical: false);
                return;
            }
            HelpMaps.CloseUpAll(LivingWorldComponent.Instance);
            if (!Couriers.CanPrepareForRemoval(out _))
            {
                MessageLines.Send("LW_Courier_RemovalPending".Translate(), MessageTypeDefOf.RejectInput, historical: false);
                return;
            }
            using var removal = new RemovalScope();
            var initial = WorldParty.All.ToArray();
            try
            {
                if (!TrySettleEnvoys()) return;
                if (!Couriers.PrepareForRemoval(LivingWorldComponent.Instance))
                {
                    PreparationFailed("LW_Courier_RemovalPending".Translate());
                    return;
                }
                if (!Mourners.PrepareForRemoval(LivingWorldComponent.Instance))
                {
                    PreparationFailed("LW_Mourner_RemovalPending".Translate());
                    return;
                }
                Abroad.Notify_PreparedForRemoval(LivingWorldComponent.Instance);
                if (!CheckRecovered()) return;
            }
            catch (System.Exception ex)
            {
                LWLog.Warning($"Preparation interrupted: {ex}");
                StopPreparation(null);
                return;
            }
            // Tribute has no verifiable receipt here. Leave paid convoys in transit until their own worker finishes.
            // Before the parties go: contracts under way end here, not as a band or an envoy lost on the road.
            Invitations.Notify_PreparedForRemoval(LivingWorldComponent.Instance);
            Bridge.Notify_VisitsPreparedForRemoval(LivingWorldComponent.Instance);
            HiredBands.Notify_PreparedForRemoval(LivingWorldComponent.Instance);
            RequestedTraders.Notify_PreparedForRemoval(LivingWorldComponent.Instance); // requested caravans on the road go back to vanilla's queue
            Revenge.Notify_PreparedForRemoval(LivingWorldComponent.Instance);
            Houses.Notify_PreparedForRemoval(LivingWorldComponent.Instance); // the seat and heir records leave with the save
            Oaths.Notify_PreparedForRemoval(LivingWorldComponent.Instance);
            Wards.Notify_PreparedForRemoval(LivingWorldComponent.Instance);
            Frontier.Notify_PreparedForRemoval(LivingWorldComponent.Instance); // frontier expeditions end here: parties turn back, every record and report clears
            foreach (WorldParty p in WorldParty.All.ToArray())
            {
                try { p.Destroy(); }
                catch (System.Exception ex)
                {
                    LWLog.Warning($"Could not remove party {p.ID}: {ex}");
                    StopPreparation(p);
                    return;
                }
                if (!p.Destroyed) { StopPreparation(p); return; }
            }
            RuinExpeditions.Notify_PreparedForRemoval(LivingWorldComponent.Instance);
            // Letters of our own class would not load without the mod (the archive keeps them too).
            // Every letter class of this mod (tribute, ransom, audience, plea, a free town's war and threat): marked answered so removing it fires nothing.
            foreach (Letter l in Find.LetterStack.LettersListForReading.ToArray())
                if (l.GetType().Assembly == typeof(LivingWorldMod).Assembly)
                {
                    if (l is ChoiceLetter_TributeDemand t) t.answered = true;
                    if (l is ChoiceLetter_RulerAudience r) r.answered = true;
                    if (l is ChoiceLetter_TributaryWar w) w.MarkAnswered();
                    if (l is ChoiceLetter_TributaryThreat th) th.MarkAnswered();
                    Find.LetterStack.RemoveLetter(l);
                }
            foreach (IArchivable a in Find.Archive.ArchivablesListForReading.ToArray())
                if (a.GetType().Assembly == typeof(LivingWorldMod).Assembly) Find.Archive.Remove(a);
            RemovalAccess.LetterQueue(Find.LetterStack).RemoveAll(l => l is ChoiceLetter_ArrivalHold);
            FaithSpread.Notify_PreparedForRemoval(LivingWorldComponent.Instance);
            LivingWorldComponent.Instance.lw_homeward = null; // parties have disbanded, anyone still walking out keeps the game's own release job
            LivingWorldComponent.Instance.lw_downed = null;
            notHome = Taken.Notify_PreparedForRemoval(LivingWorldComponent.Instance, notHome); // whom the captors hold stays on the game's own list; not before the parties are gone, for the mod goes on when one stays
            Tributaries.Notify_PreparedForRemoval(LivingWorldComponent.Instance);
            Commissions.Notify_PreparedForRemoval(LivingWorldComponent.Instance);
            PurchaseOrders.Notify_PreparedForRemoval(LivingWorldComponent.Instance);
            RoadContracts.Notify_PreparedForRemoval(LivingWorldComponent.Instance);
            FriendsInside.Notify_PreparedForRemoval(LivingWorldComponent.Instance); // also resets its statics (its own three thoughts are covered below as well)
            Sieges.Notify_PreparedForRemoval(LivingWorldComponent.Instance);
            ArmsTrade.Notify_PreparedForRemoval(LivingWorldComponent.Instance);
            DrugTrade.Notify_PreparedForRemoval();
            Sickness.Reset();
            Camps.Notify_PreparedForRemoval(LivingWorldComponent.Instance);
            TownThreats.Notify_PreparedForRemoval(LivingWorldComponent.Instance);
            HelpMaps.Notify_PreparedForRemoval(LivingWorldComponent.Instance);
            Bounties.Notify_PreparedForRemoval(LivingWorldComponent.Instance); // open bounties end and refund their escrow
            WarDead.Notify_PreparedForRemoval(LivingWorldComponent.Instance); // open requests for a body end silently
            Reeve.Notify_PreparedForRemoval(LivingWorldComponent.Instance); // Cassandra tells the story from here
            RemoveOwnThoughts();
            RemoveOwnInteractions();
            LivingWorldComponent.Instance.followed.Clear(); // no follow letters while a prepared save still runs
            Follows.Revision++;
            LivingWorldComponent.Instance.pendingSplits.Clear();
            LivingWorldComponent.Instance.preparedForRemoval = true;
            HospitalRoster.Clear();
            foreach (Settlement town in Find.WorldObjects.Settlements)
                if (town.GetComponent<CompSettlementLife>() is { } life) { life.LastTrade = null; life.recoveryTicks?.Clear(); life.risingUntil = -1; }
            // The followup memories a prepared save must not carry, cleared alongside the last trade: famine
            // recoveries, pending succession strings, the dated road history. Historical facts stay untouched.
            foreach (CompSettlementLife life in LivingWorldComponent.Instance.activeSettlements)
                if (life != null) life.recoveryTicks?.Clear();
            foreach (FactionState fs in LivingWorldComponent.Instance.factionStates)
                if (fs != null)
                {
                    fs.pendingNewHouse = false;
                    fs.pendingOldHouse = null;
                    fs.pendingOldGenerations = 0;
                    fs.pendingOutgoing = null;
                    fs.pendingIncoming = null;
                }
            if (Roads.State is { } roadState)
            {
                roadState.history.Clear();
                roadState.historyIndex?.Clear();
                roadState.historyVersion++;
            }
            Territory.Clear();
            Roads.Notify_PreparedForRemoval();
            if (notHome.Count > 0)
                MessageLines.Send("LW_Taken_RemovalNotHome".Translate(notHome.Select(p => p.LabelShort).ToCommaList(useAnd: true).Named("NAMES")).Resolve(), MessageTypeDefOf.CautionInput, historical: false);
            MessageLines.Send("LW_Settings_PreparedRemoval".Translate(initial.Count(p => p.Destroyed)), MessageTypeDefOf.TaskCompletion, historical: false);
        }

        internal static void ReEnable(LivingWorldComponent comp)
        {
            comp.preparedForRemoval = false;
            comp.ReconcileLoadedWorld();
            Feuds.RebuildHunters(comp);
            Tributaries.ReconcileSafe(comp); // what happened to held towns meanwhile, before anything else acts on them
            Territory.Rebuild(comp); // a fresh picture before anything reads it
            MessageLines.Send("LW_Settings_ReEnabled".Translate(), MessageTypeDefOf.TaskCompletion, historical: false);
        }

        /// <summary>
        /// Takes every memory whose def this mod added (the LW_ thoughts of Defs/Thoughts) from every pawn that can be
        /// saved; the mod has no hediff, trait or record defs. Returns how many went.
        /// </summary>
        internal static int RemoveOwnThoughts()
        {
            ModContentPack pack = LoadedModManager.GetMod<LivingWorldMod>()?.Content;
            if (pack == null) return 0;
            int n = 0;
            foreach (Pawn p in PawnsFinder.AllMapsWorldAndTemporary_AliveOrDead.ToList())
            {
                MemoryThoughtHandler memories = p.needs?.mood?.thoughts?.memories;
                if (memories == null) continue;
                foreach (Thought_Memory m in memories.Memories.Where(m => m.def?.modContentPack == pack).ToList())
                {
                    memories.RemoveMemory(m);
                    n++;
                }
            }
            return n;
        }

        /// <summary>
        /// Vanilla fields used by removal preparation, in a class of their own (initialised on first use): FieldRefAccess
        /// throws for a field a game patch renamed, and that must break the removal only, not the mod.
        /// </summary>
        private static class RemovalAccess
        {
            internal static readonly AccessTools.FieldRef<LetterStack, System.Collections.Generic.List<Letter>> LetterQueue =
                AccessTools.FieldRefAccess<LetterStack, System.Collections.Generic.List<Letter>>("letterQueue");
            internal static readonly AccessTools.FieldRef<PlayLogEntry_Interaction, InteractionDef> PlayLogInteraction =
                AccessTools.FieldRefAccess<PlayLogEntry_Interaction, InteractionDef>("intDef");
            internal static readonly AccessTools.FieldRef<Pawn_InteractionsTracker, InteractionDef> LastInteraction =
                AccessTools.FieldRefAccess<Pawn_InteractionsTracker, InteractionDef>("lastInteractionDef");
        }

        /// <summary>
        /// Takes the mod's interactions out of what is saved (play log entries and the last interaction a pawn remembers),
        /// since a save loaded without the mod has no such InteractionDef. Returns how many went.
        /// </summary>
        internal static int RemoveOwnInteractions()
        {
            ModContentPack pack = LoadedModManager.GetMod<LivingWorldMod>()?.Content;
            if (pack == null) return 0;
            int n = Find.PlayLog?.AllEntries.RemoveAll(e => e is PlayLogEntry_Interaction i && RemovalAccess.PlayLogInteraction(i)?.modContentPack == pack) ?? 0;
            foreach (Pawn p in PawnsFinder.AllMapsWorldAndTemporary_AliveOrDead.ToList())
            {
                Pawn_InteractionsTracker t = p.interactions;
                if (t == null || RemovalAccess.LastInteraction(t)?.modContentPack != pack) continue;
                RemovalAccess.LastInteraction(t) = null;
                n++;
            }
            return n;
        }

        // The window is a scroll view: the first column alone is taller than the 584 px the mod settings dialog gives (a toggle past the bottom could not be
        // clicked). The height is the tallest column of the last frame, so the first frame clips and every later one shows it all.
        private Vector2 settingsScroll;
        private float settingsHeight;

        private readonly record struct SettingsRow(string Key, string Text, System.Action<string> Draw);

        private static void DrawGroup(System.Collections.Generic.List<SettingsRow> rows, Listing_Standard list)
        {
            var comparer = System.StringComparer.CurrentCultureIgnoreCase;
            rows.Sort((a, b) =>
            {
                int order = comparer.Compare(a.Text, b.Text);
                return order != 0 ? order : System.StringComparer.Ordinal.Compare(a.Key, b.Key);
            });
            var (ideology, biotech, classic) = SettingsSearch.WindowFlags();
            foreach (var row in rows)
            {
                row.Draw(row.Text);
                // A stored option whose gate is closed says why (existing capability checks only), and what the
                // player stored behind it. The rows keep their bindings: sorting moves the whole row.
                string reason = SettingsSearch.ReasonText(row.Key, Stored, ideology, biotech, classic);
                string stored = SettingsSearch.StoredChoice(row.Key, Stored, ideology, biotech, classic);
                if (reason != null || stored != null)
                {
                    Color color = GUI.color;
                    GUI.color = Color.gray;
                    Text.Font = GameFont.Tiny;
                    if (reason != null) list.Label(reason);
                    if (stored != null) list.Label(stored);
                    Text.Font = GameFont.Small;
                    GUI.color = color;
                }
            }
            rows.Clear();
        }

        internal static void NotifyVisitSettingsChanged()
        {
            if (Current.ProgramState != ProgramState.Playing || LivingWorldComponent.Instance is not { } comp || comp.world != Find.World) return;
            Invitations.ObserveSettings();
            Mourners.Notify_SettingChanged(comp);
        }

        private static void DrawBanditCampFrequency(Listing_Standard list, LivingWorldSettings s)
        {
            float shown = s.BanditCampFrequency;
            var label = "LW_Settings_BanditCampFrequency".Translate(shown.ToString("0.##"));
            string tip = Tuning.T == null ? string.Empty : "LW_Settings_BanditCampFrequencyDesc".Translate(
                Camps.ScaledCampCap(Tuning.T.banditMaxCamps, shown), Camps.ScaledCampCap(Tuning.T.banditMaxWorld, shown));
            list.Label(label, tooltip: tip);
            float edited = list.Slider(shown, 0f, LivingWorldSettings.BanditCampFrequencyMax);
            if (edited != shown) s.banditCampFrequency = LivingWorldSettings.NormalizeBanditCampFrequency(edited);
        }

        /// <summary>Grey and without the mouse while the switch above it is off: the slider keeps its place.</summary>
        private static void DrawTownThreatFrequency(Listing_Standard list, LivingWorldSettings s)
        {
            float shown = s.TownThreatFrequency;
            string tip = Tuning.T == null ? string.Empty : "LW_Settings_TownThreatsFrequencyDesc".Translate(
                shown.ToString("0.#"), TownThreats.NearAYear(3, shown).ToString("0.#"), TownThreats.RestDays(shown));
            Color color = GUI.color;
            if (!s.townThreats) GUI.color = Color.gray;
            list.Label("LW_Settings_TownThreatsFrequency".Translate(shown.ToString("0.#")), tooltip: tip);
            GUI.color = color;
            Rect rail = list.GetRect(22f);
            if (s.townThreats || Event.current.type == EventType.Repaint)
            {
                float edited = Widgets.HorizontalSlider(rail, shown, LivingWorldSettings.TownThreatFrequencyMin, LivingWorldSettings.TownThreatFrequencyMax);
                if (!s.townThreats) Widgets.DrawBoxSolid(rail, Widgets.WindowBGFillColor.ToTransparent(0.6f)); // the slider sets its own colours
                else if (edited != shown) s.townThreatFrequency = LivingWorldSettings.NormalizeTownThreatFrequency(edited);
            }
            list.Gap(list.verticalSpacing);
        }

        /// <summary>Called when the mod settings dialog closes: drop the transient history numeric buffer so a reopen starts clean (the stored value is already saved).</summary>
        public override void WriteSettings()
        {
            if (Current.ProgramState == ProgramState.Playing && LivingWorldComponent.Instance?.world == Find.World)
            {
                if (!Sickness.On) Sickness.Reset();
                else if (!TaintedFood.On) TaintedFood.Reset();
                TownThreats.DropIfOff(LivingWorldComponent.Instance);
            }
            try { base.WriteSettings(); }
            finally { historyBuffer = null; lapseYearsBuffer = null; historyDevMode = null; settingsSearch = null; }
        }

        /// <summary>Per-enum cache of the choice labels: the rows ask on every GUI event, so each word is built
        /// once per language and shared by the row button and the menu it opens.</summary>
        private static class ChoiceLabels<T> where T : struct, System.Enum
        {
            internal static readonly Dictionary<(string Prefix, T Value), string> Labels = new();
            internal static LoadedLanguage Language;
        }

        /// <summary>One enum value's label: the translated Keyed word, capitalised the same on the row button and in the menu.</summary>
        private static string ChoiceLabel<T>(string keyPrefix, T value) where T : struct, System.Enum
        {
            if (!ReferenceEquals(ChoiceLabels<T>.Language, LanguageDatabase.activeLanguage))
            {
                ChoiceLabels<T>.Labels.Clear();
                ChoiceLabels<T>.Language = LanguageDatabase.activeLanguage;
            }
            (string, T) key = (keyPrefix, value);
            if (ChoiceLabels<T>.Labels.TryGetValue(key, out string label)) return label;
            label = (keyPrefix + value).Translate().Resolve().CapitalizeFirst();
            ChoiceLabels<T>.Labels[key] = label;
            return label;
        }

        /// <summary>The menu a choice row opens: one entry per enum value in append-only order, the current one ticked.</summary>
        private static FloatMenu ChoiceMenu<T>(string keyPrefix, T current, System.Action<T> pick) where T : struct, System.Enum
        {
            var options = new List<FloatMenuOption>();
            foreach (T value in System.Enum.GetValues(typeof(T)))
            {
                T choice = value;
                string label = ChoiceLabel(keyPrefix, choice);
                options.Add(System.Collections.Generic.EqualityComparer<T>.Default.Equals(choice, current)
                    ? new FloatMenuOption(label, () => pick(choice), (Texture2D)null, Color.white, MenuOptionPriority.Default, null, null, 24f,
                        rect => { Widgets.CheckboxDraw(rect.x, rect.y + (rect.height - 24f) / 2f, true, false); return false; },
                        null, true, 0, HorizontalJustification.Left, true)
                    : new FloatMenuOption(label, () => pick(choice), (Texture2D)null, Color.white));
            }
            return new FloatMenu(options);
        }

        public override void DoSettingsWindowContents(Rect inRect)
        {
            LivingWorldSettings s = stored;
            bool contractsOn = Current.ProgramState == ProgramState.Playing && RoadContracts.Active;
            var view = new Rect(0f, 0f, inRect.width - 16f, Mathf.Max(settingsHeight, inRect.height));
            Widgets.BeginScrollView(inRect, ref settingsScroll, view);
            var list = new Listing_Standard { ColumnWidth = (view.width - 34f) / 2f, maxOneColumn = true };
            list.Begin(view);
            // Conflicting mods (IncompatibleMods): each line in red, first; nothing is switched off.
            System.Collections.Generic.List<string> conflicts = null;
            try
            {
                conflicts = IncompatibleMods.Lines();
            }
            catch (System.Exception e)
            {
                LWLog.ErrorOnce("conflict lines: " + e, 0x4c57_1003);
            }
            if (conflicts != null && conflicts.Count > 0)
            {
                foreach (string line in conflicts)
                {
                    GUI.color = ColorLibrary.RedReadable;
                    list.Label(line);
                }
                GUI.color = Color.white;
                list.Gap();
            }
            // With no conflict line the cached adapter status proves no conflict; one calm line says so.
            string integration = SettingsSearch.IntegrationNote(conflicts);
            if (integration != null) list.Label(integration);
            // Search over the translated labels; the index is cached by language and binding.
            string query = settingsSearch;
            string typed = list.TextEntryLabeled("LW_Settings_Search".Translate(), query ?? string.Empty);
            if (typed != (query ?? string.Empty)) settingsSearch = typed;
            query = settingsSearch;
            if (!query.NullOrEmpty() && list.ButtonText("LW_Settings_SearchClear".Translate()))
            {
                settingsSearch = null;
                query = null;
            }
            if (list.ButtonTextLabeled("LW_Settings_GlossaryDesc".Translate(), "LW_Settings_Glossary".Translate())
                && Find.WindowStack.WindowOfType<Dialog_Glossary>() == null)
                Find.WindowStack.Add(new Dialog_Glossary());
            bool filtering = !query.NullOrEmpty();
            int matched = filtering ? SettingsSearch.MatchCount(query) : -1;
            // The matched keys come from the cached single match pass (one pass per search revision +
            // language); the draw loop indexes the set instead of re-running a capturing lookup per row.
            var matchedKeys = filtering ? SettingsSearch.MatchedKeys(query) : null;
            if (filtering && matched == 0) list.Label(SettingsSearch.NoneText(query));
            if (!filtering || matched > 0) list.Label("LW_Settings_Simulation".Translate());
            // Resolve labels once per draw. During a sort the rows carry their field bindings and any controls below them.
            var rows = new System.Collections.Generic.List<SettingsRow>(30);
            void Add(string key, System.Action<string> draw) => rows.Add(new SettingsRow(key, key.Translate(), draw));
            void DrawGroupFiltered()
            {
                if (filtering)
                    for (int i = rows.Count - 1; i >= 0; i--)
                        if (!matchedKeys.Contains(rows[i].Key)) rows.RemoveAt(i);
                DrawGroup(rows, list);
            }

            bool hadParties = s.worldParties, hadFigures = s.figures, hadWarDead = s.warDead;
            Add("LW_Settings_Economy", text =>
            {
                bool economy = s.simulateEconomy;
                list.CheckboxLabeled(text, ref s.simulateEconomy, "LW_Settings_EconomyDesc".Translate());
                if (s.simulateEconomy != economy && Current.ProgramState == ProgramState.Playing) WorldOverlay.InvalidateAll(); // the heatmaps need it: drawn afresh either way
            });
            Add("LW_Settings_Diplomacy", text => list.CheckboxLabeled(text, ref s.simulateDiplomacy, "LW_Settings_DiplomacyDesc".Translate()));
            Add("LW_Settings_Warfare", text => list.CheckboxLabeled(text, ref s.simulateWarfare, "LW_Settings_WarfareDesc".Translate()));
            Add("LW_Settings_Conquest", text => list.CheckboxLabeled(text, ref s.allowConquest, "LW_Settings_ConquestDesc".Translate()));
            Add("LW_Settings_Tributaries", text => list.CheckboxLabeled(text, ref s.tributaries, "LW_Settings_TributariesDesc".Translate()));
            Add("LW_Settings_HireBands", text => list.CheckboxLabeled(text, ref s.hireWarBands, "LW_Settings_HireBandsDesc".Translate()));
            Add("LW_Settings_ArmsTrade", text => list.CheckboxLabeled(text, ref s.armsTrade, "LW_Settings_ArmsTradeDesc".Translate()));
            Add("LW_Settings_DrugEpidemics", text => list.CheckboxLabeled(text, ref s.drugEpidemics, "LW_Settings_DrugEpidemicsDesc".Translate()));
            Add("LW_Settings_SilentTowns", text => list.CheckboxLabeled(text, ref s.silentTowns, "LW_Settings_SilentTownsDesc".Translate(
                PlagueTravel.SpreadKey.Translate().Named("SPREAD"))));
            if (ModsConfig.AnomalyActive)
                Add("LW_Settings_AnomalyTowns", text => list.CheckboxLabeled(text, ref s.anomalyTowns, "LW_Settings_AnomalyTownsDesc".Translate()));
            if (TownPatients.Active)
                Add("LW_Settings_TownPatients", text => list.CheckboxLabeled(text, ref s.townPatients, "LW_Settings_TownPatientsDesc".Translate()));
            Add("LW_Settings_Sieges", text => list.CheckboxLabeled(text, ref s.sieges, "LW_Settings_SiegesDesc".Translate()));
            Add("LW_Settings_BanditCampFrequency", _ => DrawBanditCampFrequency(list, s));
            Add("LW_Settings_TownThreats", text => list.CheckboxLabeled(text, ref s.townThreats, "LW_Settings_TownThreatsDesc".Translate()));
            // Sorted by the switch's own text, and by the longer key after it: always directly below the switch.
            rows.Add(new SettingsRow("LW_Settings_TownThreatsFrequency", "LW_Settings_TownThreats".Translate(), _ => DrawTownThreatFrequency(list, s)));
            Add("LW_Settings_ReclaimWars", text => list.CheckboxLabeled(text, ref s.reclaimWars, "LW_Settings_ReclaimWarsDesc".Translate()));
            Add("LW_Settings_Expansion", text => list.CheckboxLabeled(text, ref s.allowExpansion, "LW_Settings_ExpansionDesc".Translate()));
            Add("LW_Settings_Frontier", text =>
            {
                var comp = LivingWorldComponent.Instance;
                if (Current.ProgramState != ProgramState.Playing || comp == null || comp.world != Find.World)
                {
                    bool on = s.frontierExpeditions;
                    list.CheckboxLabeled(text, ref on, "LW_Settings_FrontierDesc".Translate());
                    s.ChooseFrontier(on);
                    return;
                }
                bool previous = comp.frontierEnabled;
                list.CheckboxLabeled(text, ref comp.frontierEnabled, "LW_Settings_FrontierDesc".Translate());
                if (previous != comp.frontierEnabled) Frontier.Notify_SettingChanged(comp);
            });
            Add("LW_Settings_FactionsLearn", text => list.CheckboxLabeled(text, ref s.factionsLearn, "LW_Settings_FactionsLearnDesc".Translate()));
            Add("LW_Settings_Parties", text => list.CheckboxLabeled(text, ref s.worldParties, "LW_Settings_PartiesDesc".Translate()));
            Add("LW_Settings_WarBands", text => list.CheckboxLabeled(text, ref s.raidsAsWarBands, "LW_Settings_WarBandsDesc".Translate()));
            Add("LW_Settings_AidFromTowns", text => list.CheckboxLabeled(text, ref s.aidFromTowns,
                Tuning.T == null ? string.Empty : "LW_Settings_AidFromTownsDesc".Translate(Tuning.T.aidShare.ToStringPercent(), Tuning.T.aidReachFoot.ToString("0"), Tuning.T.aidReachAir.ToString("0"))));
            Add("LW_Settings_RequestedCaravansWalk", text => list.CheckboxLabeled(text, ref s.requestedCaravansWalk, "LW_Settings_RequestedCaravansWalkDesc".Translate()));
            Add("LW_Settings_ArrivalHolds", text => list.CheckboxLabeled(text, ref s.arrivalHolds, "LW_Settings_ArrivalHoldsDesc".Translate()));
            Add("LW_Settings_Markets", text => list.CheckboxLabeled(text, ref s.marketPrices, "LW_Settings_MarketsDesc".Translate()));
            Add("LW_Settings_Figures", text => list.CheckboxLabeled(text, ref s.figures, "LW_Settings_FiguresDesc".Translate()));
            Add("LW_Settings_QuestsReadWorld", text => list.CheckboxLabeled(text, ref s.questsReadWorld, "LW_Settings_QuestsReadWorldDesc".Translate()));
            Add("LW_Settings_PurchaseOrders", text => list.CheckboxLabeled(text, ref s.purchaseOrders, "LW_Settings_PurchaseOrdersDesc".Translate()));
            Add("LW_Settings_Borders", text =>
            {
                bool borders = s.borders;
                list.CheckboxLabeled(text, ref s.borders, "LW_Settings_BordersDesc".Translate());
                if (s.borders != borders) Territory.Notify_BordersSettingChanged();
            });
            Add("LW_Settings_Roads", text =>
            {
                bool roads = s.roads;
                list.CheckboxLabeled(text, ref s.roads, "LW_Settings_RoadsDesc".Translate());
                if (s.roads != roads) Roads.Notify_RoadsSettingChanged();
            });
            Add("LW_Settings_RoadContracts", text => list.CheckboxLabeled(text, ref s.roadContracts, "LW_Settings_RoadContractsDesc".Translate()));
            Add("LW_Settings_TownMaps", text => list.CheckboxLabeled(text, ref s.townMaps, "LW_Settings_TownMapsDesc".Translate()));
            Add("LW_Settings_FriendsInside", text => list.CheckboxLabeled(text, ref s.friendsInside,
                Tuning.T == null ? string.Empty : "LW_Settings_FriendsInsideDesc".Translate(Tuning.T.friendsPerFigure.ToStringPercent(), Tuning.T.friendsMaxShare.ToStringPercent())));
            Add("LW_Settings_Hostages", text => list.CheckboxLabeled(text, ref s.hostages, "LW_Settings_HostagesDesc".Translate()));
            Add("LW_Settings_Abroad", text => list.CheckboxLabeled(text, ref s.abroad, "LW_Settings_AbroadDesc".Translate()));
            Add("LW_Settings_Bounties", text => list.CheckboxLabeled(text, ref s.bounties, "LW_Settings_BountiesDesc".Translate()));
            Add("LW_Settings_WarDead", text => list.CheckboxLabeled(text, ref s.warDead, "LW_Settings_WarDeadDesc".Translate()));
            DrawGroupFiltered();
            if ((hadParties && !s.worldParties) || (hadFigures && !s.figures) || (hadWarDead && !s.warDead))
            {
                NotifyVisitSettingsChanged();
            }
            list.Gap(6f);
            if (!filtering || matched > 0) list.Label("LW_Settings_Dlc".Translate());
            void Expansion(string key, bool active, string dlc, System.Action<string> draw)
            {
                if (active)
                {
                    Add(key, draw);
                    return;
                }
                string label = key.Translate() + " (" + "LW_Settings_NeedsDlc".Translate(dlc) + ")";
                rows.Add(new SettingsRow(key, label, text =>
                {
                    Color color = GUI.color;
                    GUI.color = Color.gray;
                    list.Label(text, tooltip: (key + "Desc").Translate());
                    GUI.color = color;
                }));
            }
            Expansion("LW_Settings_Faiths", ModsConfig.IdeologyActive, "Ideology", text =>
            {
                bool faiths = s.faiths;
                list.CheckboxLabeled(text, ref s.faiths, "LW_Settings_FaithsDesc".Translate());
                if (s.faiths != faiths && Current.ProgramState == ProgramState.Playing) WorldOverlay.InvalidateAll();
            });
            Expansion("LW_Settings_FaithSpread", ModsConfig.IdeologyActive, "Ideology",
                text => list.CheckboxLabeled(text, ref s.faithSpread, "LW_Settings_FaithSpreadDesc".Translate()));
            Expansion("LW_Settings_Xenotypes", ModsConfig.BiotechActive, "Biotech",
                text => list.CheckboxLabeled(text, ref s.xenotypes, "LW_Settings_XenotypesDesc".Translate()));
            Expansion("LW_Settings_LandRecovers", ModsConfig.BiotechActive, "Biotech", text =>
            {
                // Another mod recovers the land: the row names it and ours steps back.
                if (LandRecovery.OtherMod is string other)
                {
                    Color color = GUI.color;
                    GUI.color = Color.gray;
                    list.Label(text + " (" + "LW_Settings_LandRecoversOtherMod".Translate(other) + ")", tooltip: "LW_Settings_LandRecoversDesc".Translate());
                    GUI.color = color;
                    return;
                }
                list.CheckboxLabeled(text, ref s.landRecovers, "LW_Settings_LandRecoversDesc".Translate());
            });
            DrawGroupFiltered();
            list.NewColumn();
            if (!filtering || matched > 0) list.Label("LW_Settings_Presentation".Translate());
            if (SettingsSearch.Shown("LW_Settings_Letters", query))
            {
                if (list.ButtonTextLabeled("LW_Settings_Letters".Translate(), ChoiceLabel("LW_LetterPolicy_", s.letterPolicy), tooltip: "LW_Sign_Letters".Translate()))
                    Find.WindowStack.Add(ChoiceMenu("LW_LetterPolicy_", s.letterPolicy, v => s.letterPolicy = v));
            }
            if (SettingsSearch.Shown("LW_Settings_DigestDays", query))
            {
                list.Label(CountLabel.Of("LW_Settings_DigestDays", s.digestDays));
                s.digestDays = (int)list.Slider(s.digestDays, 1, 15);
                // The digest days are stored but inert while letters are off.
                string digestReason = SettingsSearch.ReasonText("LW_Settings_DigestDays", s, ModsConfig.IdeologyActive, ModsConfig.BiotechActive, Current.Game?.World?.ideoManager?.classicMode ?? false);
                if (digestReason != null)
                {
                    Color color = GUI.color;
                    GUI.color = Color.gray;
                    Text.Font = GameFont.Tiny;
                    list.Label(digestReason);
                    Text.Font = GameFont.Small;
                    GUI.color = color;
                }
            }
            if (SettingsSearch.Shown("LW_Settings_ShowBorders", query))
            {
                if (list.ButtonTextLabeled("LW_Settings_ShowBorders".Translate(), WorldOverlay.ModeLabel(s.overlayMode, s.overlayMode == WorldOverlayMode.Shortage ? WorldOverlay.ShortageCommodity : null).CapitalizeFirst()))
                    Find.WindowStack.Add(new FloatMenu(WorldOverlay.MenuOptions()));
            }
            // Map detail, beside the overlay row. Display only; the label states the impact, Current is today's
            // look and the reset target (appearance only, never the simulation).
            if (SettingsSearch.Shown("LW_Settings_MapDetail", query))
            {
                if (list.ButtonTextLabeled("LW_Settings_MapDetail".Translate(), ChoiceLabel("LW_MapDetail_", s.mapDetail), tooltip: "LW_Settings_MapDetailDesc".Translate()))
                    Find.WindowStack.Add(ChoiceMenu("LW_MapDetail_", s.mapDetail, v => s.mapDetail = v));
                if (s.mapDetail != MapDetailLevel.Current && list.ButtonText("LW_Settings_MapDetailReset".Translate()))
                    s.ResetMapDetail();
            }
            // Which pair of marks the world map puts on a group. Display only; the world-map button beside the
            // overlay picker toggles the same stored value.
            if (SettingsSearch.Shown("LW_Settings_RelationMarks", query)
                && list.ButtonTextLabeled("LW_Settings_RelationMarks".Translate(), ChoiceLabel("LW_RelationMarks_", s.relationMarks),
                tooltip: "LW_Settings_RelationMarksDesc".Translate()))
                Find.WindowStack.Add(ChoiceMenu("LW_RelationMarks_", s.relationMarks, s.ChooseRelationMarks));
            // The legends' placement back to today's (shown only while a legend was moved or resized).
            if (s.LegendMoved && SettingsSearch.Shown("LW_Settings_LegendReset", query) && list.ButtonText("LW_Settings_LegendReset".Translate()))
                s.ResetLegendPlacement();
            list.Gap();
            if (!filtering || matched > 0) list.Label("LW_Settings_Scale".Translate());
            if (SettingsSearch.Shown("LW_Settings_Danger", query))
            {
                if (list.ButtonTextLabeled("LW_Settings_Danger".Translate(), ChoiceLabel("LW_WorldDanger_", s.worldDanger), tooltip: "LW_Settings_DangerDesc".Translate()))
                    Find.WindowStack.Add(ChoiceMenu("LW_WorldDanger_", s.worldDanger, v => { s.worldDanger = v; Revenge.DangerChanged(); }));
            }
            if (SettingsSearch.Shown("LW_Settings_HistoryYears", query))
            {
                bool devHistory = Prefs.DevMode;
            if (historyDevMode != devHistory || s.historyYears != historyLastValue) historyBuffer = null;
            int historyCap = devHistory ? WorldHistory.MaxYears : WorldHistory.NormalHistoryYears;
            int historyShown = Mathf.Min(s.historyYears, historyCap);
            list.Label(CountLabel.Of("LW_Settings_HistoryYears", historyShown), tooltip: "LW_Settings_HistoryYearsDesc".Translate());
            int historyDragged = (int)list.Slider(historyShown, 0, historyCap);
            int historyNext = HistoryAfterSlider(s.historyYears, historyDragged, devHistory);
            if (historyNext != s.historyYears) { s.historyYears = historyNext; historyBuffer = null; }
            if (!devHistory && s.historyYears > historyCap)
                list.Label("LW_Settings_HistoryYearsStored".Translate(s.historyYears, WorldHistory.NormalHistoryYears));
            if (devHistory)
            {
                Text.Font = GameFont.Tiny;
                list.Label("LW_Settings_HistoryYearsDev".Translate(WorldHistory.MaxYears));
                Text.Font = GameFont.Small;
                list.TextFieldNumeric(ref s.historyYears, ref historyBuffer, 0, WorldHistory.MaxYears);
            }
                historyDevMode = devHistory;
                historyLastValue = s.historyYears;
            }
            // Additive keys; a config without them reads the defaults (on, light, ETA on).
            Add("LW_Settings_HistoryBeforeLanding", text => list.CheckboxLabeled(text, ref s.historyBeforeLanding, "LW_Settings_HistoryBeforeLandingDesc".Translate()));
            DrawGroupFiltered(); // here, or it would come out with the next group, among the experimental switches
            if (s.historyBeforeLanding && SettingsSearch.Shown("LW_Settings_HistoryTimeLapse", query)
                && list.ButtonTextLabeled("LW_Settings_HistoryTimeLapse".Translate(), ("LW_HistoryTimeLapse_" + s.historyTimeLapse).Translate(),
                tooltip: "LW_Settings_HistoryTimeLapseDesc".Translate()))
                s.CycleHistoryTimeLapse();
            if (s.historyBeforeLanding && s.historyTimeLapse != HistoryTimeLapseMode.Off
                && SettingsSearch.Shown("LW_Settings_HistoryTimeLapseYears", query))
                list.TextFieldNumericLabeled("LW_Settings_HistoryTimeLapseYears".Translate(), ref s.historyTimeLapseYears, ref lapseYearsBuffer, 1, 50);
            Add("LW_Settings_HistoryEta", text => list.CheckboxLabeled(text, ref s.historyEta, "LW_Settings_HistoryEtaDesc".Translate()));
            DrawGroupFiltered();
            // The live count is only known with a world loaded: the main menu shows the cap alone.
            if (SettingsSearch.Shown("LW_Settings_MaxParties", query))
            {
                list.Label(Current.ProgramState == ProgramState.Playing && LivingWorldComponent.Instance != null
                    ? "LW_Settings_MaxPartiesLive".Translate(WorldParty.All.Count, s.maxParties)
                    : "LW_Settings_MaxParties".Translate(s.maxParties));
                int shown = Mathf.Min(s.maxParties, CapSliderMax); // a typed value above the bar's end must not read as a drag back to it
                int dragged = (int)list.Slider(shown, 0, CapSliderMax);
                int cap = CapAfterSlider(s.maxParties, dragged);
                if (cap != s.maxParties)
                {
                    s.maxParties = cap;
                    capBuffer = null;
                }
                Text.Font = GameFont.Tiny;
                list.Label("LW_Settings_MaxPartiesExact".Translate());
                Text.Font = GameFont.Small;
                list.TextFieldNumeric(ref s.maxParties, ref capBuffer, 0, CapEntryMax);
            }
            if (SettingsSearch.Shown("LW_Settings_WorldTraffic", query))
            {
                if (list.ButtonTextLabeled("LW_Settings_WorldTraffic".Translate(), ChoiceLabel("LW_WorldTraffic_", s.worldTraffic), tooltip: Signposts.TrafficTip()))
                    Find.WindowStack.Add(ChoiceMenu("LW_WorldTraffic_", s.worldTraffic, v => s.worldTraffic = v));
            }
            if (SettingsSearch.Shown("LW_Settings_NpcVisitors", query))
            {
                list.CheckboxLabeled("LW_Settings_NpcVisitors".Translate(), ref s.npcVisitors, "LW_Settings_NpcVisitorsDesc".Translate());
                // The visit launches check economy and world parties themselves (NpcVisits.GatesOpen,
                // PartyBudget.CanLaunchPeaceful); the directly drawn visitor row says so too.
                string visitReason = SettingsSearch.ReasonText("LW_Settings_NpcVisitors", s, ModsConfig.IdeologyActive, ModsConfig.BiotechActive, Current.Game?.World?.ideoManager?.classicMode ?? false);
                string visitStored = SettingsSearch.StoredChoice("LW_Settings_NpcVisitors", s, ModsConfig.IdeologyActive, ModsConfig.BiotechActive, Current.Game?.World?.ideoManager?.classicMode ?? false);
                if (visitReason != null || visitStored != null)
                {
                    Color color = GUI.color;
                    GUI.color = Color.gray;
                    Text.Font = GameFont.Tiny;
                    if (visitReason != null) list.Label(visitReason);
                    if (visitStored != null) list.Label(visitStored);
                    Text.Font = GameFont.Small;
                    GUI.color = color;
                }
            }
            if (SettingsSearch.Shown("LW_Settings_Pace", query))
            {
                list.Label("LW_Settings_Pace".Translate(s.pace.ToStringPercent()), tooltip: "LW_Settings_PaceDesc".Translate());
                s.pace = Mathf.Round(list.Slider(s.pace, 0.25f, 3f) * 20f) / 20f;
            }
            if (SettingsSearch.Shown("LW_Settings_WarBandHours", query))
            {
                list.Label("LW_Settings_WarBandHours".Translate(Mathf.RoundToInt(s.warBandMaxHours)), tooltip: "LW_Settings_WarBandHoursDesc".Translate());
                s.warBandMaxHours = Mathf.Round(list.Slider(s.warBandMaxHours, 6f, 120f));
            }
            if (SettingsSearch.Shown("LW_Settings_MerchantHours", query))
            {
                list.Label("LW_Settings_MerchantHours".Translate(Mathf.RoundToInt(s.merchantMaxHours)));
                s.merchantMaxHours = Mathf.Round(list.Slider(s.merchantMaxHours, 6f, 120f));
            }
            Add("LW_Settings_ShowVisitorRecalls", text => list.CheckboxLabeled(text, ref s.showVisitorRecalls, "LW_Settings_ShowVisitorRecallsDesc".Translate()));
            // The experimental followup displays, sorted like the other groups; each description states the
            // experimental, off-by-default status. Display only — the recording behind them never changes with them.
            list.Gap();
            list.Label("LW_Settings_Experimental".Translate());
            Add("LW_Settings_ShowRobberyReports", text => list.CheckboxLabeled(text, ref s.showRobberyReports, "LW_Settings_ShowRobberyReportsDesc".Translate()));
            Add("LW_Settings_ShowRoadHistory", text => list.CheckboxLabeled(text, ref s.showRoadHistory, "LW_Settings_ShowRoadHistoryDesc".Translate()));
            list.Gap();
            Add("LW_Settings_PerfLog", text =>
            {
                bool perf = s.perfLog;
                list.CheckboxLabeled(text, ref s.perfLog, "LW_Settings_PerfLogDesc".Translate());
                if (s.perfLog && !perf) StartPerfLog();
                if (PerfLog.FilePath != null)
                {
                    Text.Font = GameFont.Tiny;
                    list.Label("LW_Settings_PerfLogFile".Translate(PerfLog.FilePath));
                    Text.Font = GameFont.Small;
                }
            });
            Add("LW_Settings_RuntimeCompat", text =>
            {
                list.CheckboxLabeled(text, ref s.runtimeCompatProbe, "LW_Settings_RuntimeCompatRestart".Translate());
                if (s.runtimeCompatProbe)
                {
                    list.Label("LW_Settings_RuntimeCompatRestart".Translate());
                    list.Label("LW_Settings_RuntimeCompatStatus".Translate(
                        ("LW_RuntimeCompat_" + RuntimeCompatProbe.InstallStatus).Translate(),
                        ("LW_RuntimeCompat_" + RuntimeCompatProbe.SinkStatus).Translate(),
                        ("LW_RuntimeCompat_" + RuntimeCompatProbe.SaveStatus).Translate()));
                    list.Label("LW_Settings_RuntimeCompatProgress".Translate(RuntimeCompatProbe.Progress(false), RuntimeCompatProbe.Progress(true)));
                    list.Label((RuntimeCompatProbe.SawWorldAcrossDay
                        ? "LW_Settings_RuntimeCompatWorldViewObserved" : "LW_Settings_RuntimeCompatWorldViewPending").Translate());
                    if (RuntimeCompatProbe.FilePath is string path)
                    {
                        list.Label("LW_Settings_RuntimeCompatFile".Translate(path));
                        if (list.ButtonText((LegendsExport.CanOpenFolder ? "LW_Legends_OpenFolder" : "LW_Legends_ShowFolder").Translate()))
                        {
                            try
                            {
                                if (LegendsExport.CanOpenFolder) Application.OpenURL(RuntimeCompatProbe.Folder);
                                else Find.WindowStack.Add(new Dialog_MessageBox(System.IO.Path.GetFullPath(RuntimeCompatProbe.Folder)));
                            }
                            catch (System.Exception) { }
                        }
                    }
                }
            });
            DrawGroupFiltered();
            list.Gap();
            list.Label("LW_Report_Desc".Translate());
            if (list.ButtonText("LW_Report_Button".Translate())) ReportFile.WriteAndShow();
            LivingWorldComponent comp = Current.ProgramState == ProgramState.Playing ? LivingWorldComponent.Instance : null;
            if (comp != null && !comp.preparedForRemoval && list.ButtonText("LW_Settings_PrepareRemoval".Translate()))
                Find.WindowStack.Add(Dialog_MessageBox.CreateConfirmation("LW_Settings_PrepareRemovalConfirm".Translate(), PrepareForRemoval, destructive: true));
            if (comp != null && !comp.preparedForRemoval && list.ButtonText("LW_Settings_ResetTech".Translate()))
                Find.WindowStack.Add(Dialog_MessageBox.CreateConfirmation("LW_Settings_ResetTechConfirm".Translate(), () => KnowHow.ResetAll(comp), destructive: true));
            if (comp != null && !comp.CanAllocate) list.Label("LW_IdUnavailable".Translate(comp.IdHighWater));
            if (comp != null && comp.CanAllocate && comp.preparedForRemoval && list.ButtonText("LW_Settings_ReEnable".Translate()))
                ReEnable(comp);
            if (contractsOn && !RoadContracts.Active) RoadContracts.Notify_SwitchedOff();
            settingsHeight = list.MaxColumnHeightSeen + 6f;
            list.End();
            Widgets.EndScrollView();
        }
    }
}
