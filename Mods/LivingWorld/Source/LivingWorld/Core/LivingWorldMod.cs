using HarmonyLib;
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

    /// <summary>What the world map overlay shows (one at a time). Saved as an int, so the order is a format: append only.</summary>
    public enum WorldOverlayMode : byte { Off, Borders, WarFronts, Trade, Prosperity, Shortage, Faiths, Movement = 7 }

    /// <summary>
    /// How much extra the world map draws beyond the groups and their known destinations (v0.4, roadmap item 4.2).
    /// Display only: news, counts and the simulation never change with it. Saved as an int, so the order is a format:
    /// append only. Current (0) is today's look, the default for configs without the key, and what the reset restores.
    /// </summary>
    public enum MapDetailLevel : byte { Current, Quiet, ColonyFocused }

    public class LivingWorldSettings : ModSettings
    {
        // Subsystems
        public bool simulateEconomy = true;
        public bool simulateDiplomacy = true;
        public bool simulateWarfare = true;
        public bool allowConquest = true;
        public bool allowExpansion = true;
        /// <summary>Factions advance in know-how (Factions/KnowHow.cs). Off freezes them: the ages already learned stay in effect, none is gained.</summary>
        public bool factionsLearn = true;
        /// <summary>After winning an assault the colony may hold the town as a free town instead of razing it (Story/Tributaries.cs).</summary>
        public bool tributaries = true;
        /// <summary>The colony may pay a faction to send a war band against a town of a common enemy (Story/HiredBands.cs); needs diplomacy, parties and warfare too.</summary>
        public bool hireWarBands = true;
        /// <summary>Weapons (and medicine) the colony sells or gives a town whose faction is at war strengthen its defence and anger its enemies (Economy/ArmsTrade.cs).</summary>
        public bool armsTrade = true;
        /// <summary>A war band camps before a village or bigger for a day or two before it storms, the colony is told of marches on friends, and a caravan can attack the camp (Parties/Sieges.cs).</summary>
        public bool sieges = true;
        /// <summary>Bandits from a pirate town camp on a tile near a colony or a road, stop a travelling merchant party that enters it, and can be attacked by a caravan (Parties/Camps.cs).</summary>
        public bool banditCamps = true;
        /// <summary>Multiplier for new camp launches and admission limits. Existing bands keep moving at zero.</summary>
        public float banditCampFrequency = 1f;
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
        /// <summary>Every town keeps a mix of xenotypes that its group generation uses (Biotech only; Settlements/Peoples.cs).</summary>
        public bool xenotypes = true;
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
        // v0.4 X (user decision 2026-12-18): three experimental followup displays, OFF by default. They gate only the
        // player-facing read/display of each feature (Additive keys; a config without them reads false): the recording
        // behind them keeps running either way, so a save's data is identical and turning a switch on later shows the
        // history gathered so far.
        /// <summary>Robbery reports on followed towns (Story/Follows.cs: the Region page's robbery lines).</summary>
        public bool showRobberyReports;
        /// <summary>Dated road history rows (Systems/RoadHistory.cs: the settlement tab's delivered-vs-arrivals lines).</summary>
        public bool showRoadHistory;
        /// <summary>Visitor recollections of returned war dead (People/VisitorStories.cs: the inspect pane's return mention).</summary>
        public bool showVisitorRecalls;
        // Scale
        public int historyYears = 2;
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

        /// <summary>The reset (G1): the detail back to today's look. Appearance only — no simulation setting is touched.</summary>
        internal void ResetMapDetail() => mapDetail = MapDetailLevel.Current;

        /// <summary>A settings file from before the overlay modes has no mode (-1): the old checkbox decides. A value outside the enum is treated the same.</summary>
        internal static int MigrateOverlayMode(int raw, bool showBorders) =>
            raw >= 0 && raw <= (int)WorldOverlayMode.Movement ? raw : (int)(showBorders ? WorldOverlayMode.Borders : WorldOverlayMode.Off);

        /// <summary>A settings file from before the map detail has none (-1), or one outside the enum: today's look (Current).</summary>
        internal static int MigrateMapDetail(int raw) => raw >= 0 && raw <= (int)MapDetailLevel.ColonyFocused ? raw : (int)MapDetailLevel.Current;

        internal const float BanditCampFrequencyMax = 3f;
        internal float BanditCampFrequency => NormalizeBanditCampFrequency(banditCampFrequency);

        internal static float NormalizeBanditCampFrequency(float value)
        {
            if (!float.IsFinite(value)) return 1f;
            float clamped = Mathf.Clamp(value, 0f, BanditCampFrequencyMax);
            if (clamped == 0f) return 0f; // Canonicalize signed zero before formatting the label.
            return System.MathF.Round(clamped * 4f, System.MidpointRounding.ToEven) / 4f;
        }

        public override void ExposeData()
        {
            Scribe_Values.Look(ref simulateEconomy, "simulateEconomy", true);
            Scribe_Values.Look(ref simulateDiplomacy, "simulateDiplomacy", true);
            Scribe_Values.Look(ref simulateWarfare, "simulateWarfare", true);
            Scribe_Values.Look(ref allowConquest, "allowConquest", true);
            Scribe_Values.Look(ref allowExpansion, "allowExpansion", true);
            Scribe_Values.Look(ref factionsLearn, "factionsLearn", true);
            Scribe_Values.Look(ref tributaries, "tributaries", true);
            Scribe_Values.Look(ref hireWarBands, "hireWarBands", true);
            Scribe_Values.Look(ref armsTrade, "armsTrade", true);
            Scribe_Values.Look(ref sieges, "sieges", true);
            Scribe_Values.Look(ref banditCamps, "banditCamps", true);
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
            Scribe_Values.Look(ref faiths, "faiths", true);
            Scribe_Values.Look(ref xenotypes, "xenotypes", true);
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
            Scribe_Values.Look(ref showRobberyReports, "showRobberyReports", false);
            Scribe_Values.Look(ref showRoadHistory, "showRoadHistory", false);
            Scribe_Values.Look(ref showVisitorRecalls, "showVisitorRecalls", false);
            Scribe_Values.Look(ref historyYears, "historyYears", 2);
            if (Scribe.mode == LoadSaveMode.LoadingVars) historyYears = Mathf.Clamp(historyYears, 0, WorldHistory.MaxYears);
            Scribe_Values.Look(ref maxParties, "maxParties", 40);
            Scribe_Values.Look(ref worldTraffic, "worldTraffic", WorldTraffic.Busy);
            Scribe_Values.Look(ref npcVisitors, "npcVisitors", true);
            Scribe_Values.Look(ref pace, "pace", 1f);
            Scribe_Values.Look(ref warBandMaxHours, "warBandMaxHours", 48f);
            Scribe_Values.Look(ref merchantMaxHours, "merchantMaxHours", 48f);
            Scribe_Values.Look(ref perfLog, "perfLog");
            Scribe_Values.Look(ref runtimeCompatProbe, "runtimeCompatProbe");
            Scribe_Values.Look(ref banditCampFrequency, "banditCampFrequency", 1f);
            if (Scribe.mode == LoadSaveMode.LoadingVars) banditCampFrequency = NormalizeBanditCampFrequency(banditCampFrequency);
        }
    }

    public class LivingWorldMod : Mod
    {
        private static LivingWorldSettings stored;

        /// <summary>Everything switched off: what a save prepared for removing the mod runs with.</summary>
        private static readonly LivingWorldSettings Off = new LivingWorldSettings
        {
            simulateEconomy = false, simulateDiplomacy = false, simulateWarfare = false, allowConquest = false, allowExpansion = false, factionsLearn = false, tributaries = false, hireWarBands = false, armsTrade = false, sieges = false, banditCamps = false, reclaimWars = false,
            worldParties = false, raidsAsWarBands = false, aidFromTowns = false, requestedCaravansWalk = false, arrivalHolds = false, marketPrices = false, figures = false, questsReadWorld = false, purchaseOrders = false, borders = false, roads = false, roadContracts = false, townMaps = false, faiths = false, xenotypes = false, friendsInside = false, hostages = false, abroad = false, bounties = false, warDead = false, npcVisitors = false, showBorders = false, letterPolicy = LetterPolicy.Off,
            overlayModeRaw = (int)WorldOverlayMode.Off,
        };

        /// <summary>The player's own settings (write through this; <see cref="Settings"/> may be the shared all-off set).</summary>
        public static LivingWorldSettings Stored => stored;

        /// <summary>The cap slider covers 0-300 on a fixed-width bar: above 60 it moves in steps of 5 (40, the default, stays reachable).</summary>
        internal static int RoundPartyCap(int v) => v <= 60 ? v : Mathf.Min(CapSliderMax, (int)Mathf.Round(v / 5f) * 5);

        internal const int CapSliderMax = 300;

        /// <summary>The numeric entry for the cap accepts up to this (a typo stopper); above <see cref="CapSliderMax"/> it is experimental. A saved value is read as it is, never clamped.</summary>
        internal const int CapEntryMax = 5000;

        private static string capBuffer;

        /// <summary>The cap after the slider was drawn at <c>min(cap, CapSliderMax)</c> and returned <paramref name="dragged"/>: unchanged unless the player moved it (a typed 450 stays 450 on a redraw).</summary>
        internal static int CapAfterSlider(int cap, int dragged) => dragged == Mathf.Min(cap, CapSliderMax) ? cap : RoundPartyCap(dragged);

        private string historyBuffer;
        private bool? historyDevMode;
        private int historyLastValue;

        /// <summary>The history years after the slider was drawn at <c>min(stored, modeCap)</c> and returned <paramref name="dragged"/> (modeCap = <see cref="WorldHistory.NormalHistoryYears"/>, or <see cref="WorldHistory.MaxYears"/> in developer mode): a dormant stored value above the mode cap is preserved while the bar sits still, and a move replaces it (clamped to the mode range).</summary>
        internal static int HistoryAfterSlider(int stored, int dragged, bool devMode)
        {
            int modeCap = devMode ? WorldHistory.MaxYears : WorldHistory.NormalHistoryYears;
            return dragged == Mathf.Min(stored, modeCap) ? stored : Mathf.Clamp(dragged, 0, modeCap);
        }

        /// <summary>
        /// The settings in effect: the player's, unless the current save was prepared for removing the mod. This holds from the moment a world is being
        /// loaded or played (maps are generated in MapInitializing too), not at the main menu; the component must belong to the current world, so
        /// one left over from a previous game never switches anything off.
        /// </summary>
        public static LivingWorldSettings Settings => GameplayDisabled ? Off : stored;

        private static bool GameplayDisabled =>
            Current.ProgramState != ProgramState.Entry && LivingWorldComponent.Instance is { } c && c.world == Find.World && (c.preparedForRemoval || !c.CanAllocate);

        public LivingWorldMod(ModContentPack content) : base(content)
        {
            stored = GetSettings<LivingWorldSettings>();
        }

        public override string SettingsCategory() => "Living World";

        /// <summary>Starts the performance log (from the setting at startup, or when ticked in the settings).</summary>
        public static void StartPerfLog()
        {
            PerfLog.Enable(PerfLog.DefaultTargets, toFile: true, warnMissing: false);
            Messages.Message("LW_Settings_PerfLogStarted".Translate(PerfLog.FilePath), MessageTypeDefOf.NeutralEvent, historical: false);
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

        private static bool StopPreparation(WorldParty p)
        {
            TaggedString reason = p?.PaidTribute == true ? "LW_Audit_TributePending".Translate()
                : p?.CarryingBody == true ? "LW_Audit_BodyPending".Translate()
                : (p == null || p.BlocksPreparation && p.kind?.UsableWorker == true)
                ? "LW_Audit_Unresolved".Translate()
                : p.kind?.UsableWorker != true ? "LW_Audit_Missing".Translate()
                : p.silver > 0 ? "LW_Audit_Held".Translate(p.ID.Named("PARTY"), p.silver.Named("SILVER"))
                : "LW_Audit_Unresolved".Translate();
            Messages.Message(p == null ? reason : "LW_Audit_Blocked".Translate(p.ID.Named("PARTY"), reason.Named("REASON")),
                MessageTypeDefOf.RejectInput, historical: false);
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
        /// Leaves a save that loads cleanly without the mod: world parties (our own world object class) and our letters
        /// are removed, and this save runs with every subsystem off (other saves keep the player's settings).
        /// Settlement data lives in fields the game ignores without the mod.
        /// </summary>
        public static void PrepareForRemoval()
        {
            if (PreparingForRemoval) return;
            using var removal = new RemovalScope();
            var initial = WorldParty.All.ToArray();
            try
            {
                if (!TrySettleEnvoys()) return;
                if (!Couriers.PrepareForRemoval(LivingWorldComponent.Instance))
                {
                    Messages.Message("LW_Courier_RemovalPending".Translate(), MessageTypeDefOf.RejectInput, historical: false);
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
            Tributaries.Notify_PreparedForRemoval(LivingWorldComponent.Instance);
            Commissions.Notify_PreparedForRemoval(LivingWorldComponent.Instance);
            PurchaseOrders.Notify_PreparedForRemoval(LivingWorldComponent.Instance);
            RoadContracts.Notify_PreparedForRemoval(LivingWorldComponent.Instance);
            FriendsInside.Notify_PreparedForRemoval(LivingWorldComponent.Instance); // also resets its statics (its own three thoughts are covered below as well)
            Sieges.Notify_PreparedForRemoval(LivingWorldComponent.Instance);
            Camps.Notify_PreparedForRemoval(LivingWorldComponent.Instance);
            Bounties.Notify_PreparedForRemoval(LivingWorldComponent.Instance); // open bounties end and refund their escrow
            WarDead.Notify_PreparedForRemoval(LivingWorldComponent.Instance); // open requests for a body end silently
            RemoveOwnThoughts();
            RemoveOwnInteractions();
            LivingWorldComponent.Instance.followed.Clear(); // no follow letters while a prepared save still runs
            Follows.Revision++;
            LivingWorldComponent.Instance.pendingSplits.Clear();
            LivingWorldComponent.Instance.preparedForRemoval = true;
            foreach (Settlement town in Find.WorldObjects.Settlements)
                if (town.GetComponent<CompSettlementLife>() is { } life) { life.LastTrade = null; life.recoveryTicks?.Clear(); }
            // v0.4 G (specs/followups.md §11 G): the followup memories a prepared save must not carry, cleared alongside
            // the last trade: the famine recoveries, the pending succession strings and the dated road history with its
            // index. The historical facts stay: legends, the chronicle, the roads and the towns are untouched, and the
            // prepared save writes nothing new.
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
            Messages.Message("LW_Settings_PreparedRemoval".Translate(initial.Count(p => p.Destroyed)), MessageTypeDefOf.TaskCompletion, historical: false);
        }

        internal static void ReEnable(LivingWorldComponent comp)
        {
            comp.preparedForRemoval = false;
            comp.ReconcileLoadedWorld();
            Feuds.RebuildHunters(comp);
            Tributaries.ReconcileSafe(comp); // what happened to held towns meanwhile, before anything else acts on them
            Territory.Rebuild(comp); // a fresh picture before anything reads it
            Messages.Message("LW_Settings_ReEnabled".Translate(), MessageTypeDefOf.TaskCompletion, historical: false);
        }

        /// <summary>
        /// Takes every memory whose def this mod added (<see cref="Def.modContentPack"/> is its pack: the LW_ thoughts of Defs/Thoughts) from every pawn that can be saved
        /// (world pawns alive or dead, caravans, maps, passengers of world parties, temporary pawns), so a save loaded without the mod has no unknown ThoughtDef.
        /// Situational thoughts are not saved, and the mod has no hediff, trait or record defs (the interactions are <see cref="RemoveOwnInteractions"/>). Returns how many memories went.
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
        /// Vanilla fields used by removal preparation. Held in a class of their own (initialised on first use, not with the Mod class): FieldRefAccess throws for a
        /// field a game patch renamed, and that must break the removal only, not the mod.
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
        /// Takes the mod's interactions (the world talk and the visitors' news, <see cref="InteractionDef"/>s of its pack) out of what is saved: the play log entries of them and the last
        /// interaction a pawn remembers (null is its state before any), since a save loaded without the mod has no such InteractionDef. Returns how many went.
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

        private static void DrawGroup(System.Collections.Generic.List<SettingsRow> rows)
        {
            var comparer = System.StringComparer.CurrentCultureIgnoreCase;
            rows.Sort((a, b) =>
            {
                int order = comparer.Compare(a.Text, b.Text);
                return order != 0 ? order : System.StringComparer.Ordinal.Compare(a.Key, b.Key);
            });
            foreach (var row in rows) row.Draw(row.Text);
            rows.Clear();
        }

        private static void DrawBanditCampFrequency(Listing_Standard list, LivingWorldSettings s)
        {
            float shown = s.BanditCampFrequency;
            var label = "LW_Settings_BanditCampFrequency".Translate(shown.ToString("0.##"));
            string tip = Tuning.T == null ? string.Empty : "LW_Settings_BanditCampFrequencyDesc".Translate(
                Camps.ScaledCampCap(Tuning.T.banditMaxCamps, shown), Camps.ScaledCampCap(Tuning.T.banditMaxWorld, shown));
            if (!s.banditCamps)
            {
                Color color = GUI.color;
                GUI.color = Color.gray;
                list.Label(label, tooltip: tip);
                GUI.color = color;
                list.Gap(22f + list.verticalSpacing); // Listing_Standard.Slider without its input handler.
                return;
            }
            list.Label(label, tooltip: tip);
            float edited = list.Slider(shown, 0f, LivingWorldSettings.BanditCampFrequencyMax);
            if (edited != shown) s.banditCampFrequency = LivingWorldSettings.NormalizeBanditCampFrequency(edited);
        }

        /// <summary>Called when the mod settings dialog closes: drop the transient history numeric buffer so a reopen starts clean (the stored value is already saved).</summary>
        public override void WriteSettings()
        {
            try { base.WriteSettings(); }
            finally { historyBuffer = null; historyDevMode = null; }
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
            list.Label("LW_Settings_Simulation".Translate());
            // Resolve labels once per draw. During a sort the rows carry their field bindings and any controls below them.
            var rows = new System.Collections.Generic.List<SettingsRow>(30);
            void Add(string key, System.Action<string> draw) => rows.Add(new SettingsRow(key, key.Translate(), draw));

            bool hadParties = s.worldParties, hadFigures = s.figures;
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
            Add("LW_Settings_Sieges", text => list.CheckboxLabeled(text, ref s.sieges, "LW_Settings_SiegesDesc".Translate()));
            Add("LW_Settings_BanditCamps", text =>
            {
                list.CheckboxLabeled(text, ref s.banditCamps, "LW_Settings_BanditCampsDesc".Translate());
                DrawBanditCampFrequency(list, s);
            });
            Add("LW_Settings_ReclaimWars", text => list.CheckboxLabeled(text, ref s.reclaimWars, "LW_Settings_ReclaimWarsDesc".Translate()));
            Add("LW_Settings_Expansion", text => list.CheckboxLabeled(text, ref s.allowExpansion, "LW_Settings_ExpansionDesc".Translate()));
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
            DrawGroup(rows);
            if ((hadParties && !s.worldParties) || (hadFigures && !s.figures)) Invitations.ObserveSettings();
            list.Gap(6f);
            list.Label("LW_Settings_Dlc".Translate());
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
            Expansion("LW_Settings_Xenotypes", ModsConfig.BiotechActive, "Biotech",
                text => list.CheckboxLabeled(text, ref s.xenotypes, "LW_Settings_XenotypesDesc".Translate()));
            DrawGroup(rows);
            list.NewColumn();
            list.Label("LW_Settings_Presentation".Translate());
            if (list.ButtonTextLabeled("LW_Settings_Letters".Translate(), ("LW_LetterPolicy_" + s.letterPolicy).Translate()))
                s.letterPolicy = (LetterPolicy)(((int)s.letterPolicy + 1) % 3);
            list.Label("LW_Settings_DigestDays".Translate(s.digestDays));
            s.digestDays = (int)list.Slider(s.digestDays, 1, 15);
            if (list.ButtonTextLabeled("LW_Settings_ShowBorders".Translate(), WorldOverlay.ModeLabel(s.overlayMode, s.overlayMode == WorldOverlayMode.Shortage ? WorldOverlay.ShortageCommodity : null).CapitalizeFirst()))
                Find.WindowStack.Add(new FloatMenu(WorldOverlay.MenuOptions()));
            // v0.4, roadmap item 4.2: map detail, beside the overlay row (the world-view button is not moved, G12). Display only;
            // the label states the impact (G3), Current is today's look and the reset target (G1: appearance only, never the simulation).
            if (list.ButtonTextLabeled("LW_Settings_MapDetail".Translate(), ("LW_MapDetail_" + s.mapDetail).Translate(), tooltip: "LW_Settings_MapDetailDesc".Translate()))
                s.mapDetail = (MapDetailLevel)(((int)s.mapDetail + 1) % 3); // append-only enum order
            if (s.mapDetail != MapDetailLevel.Current && list.ButtonText("LW_Settings_MapDetailReset".Translate()))
                s.ResetMapDetail();
            list.Gap();
            list.Label("LW_Settings_Scale".Translate());
            bool devHistory = Prefs.DevMode;
            if (historyDevMode != devHistory || s.historyYears != historyLastValue) historyBuffer = null;
            int historyCap = devHistory ? WorldHistory.MaxYears : WorldHistory.NormalHistoryYears;
            int historyShown = Mathf.Min(s.historyYears, historyCap);
            list.Label("LW_Settings_HistoryYears".Translate(historyShown), tooltip: "LW_Settings_HistoryYearsDesc".Translate());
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
            // The live count is only known with a world loaded: the main menu shows the cap alone.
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
            if (list.ButtonTextLabeled("LW_Settings_WorldTraffic".Translate(), ("LW_WorldTraffic_" + s.worldTraffic).Translate(), tooltip: "LW_Settings_WorldTrafficDesc".Translate()))
                s.worldTraffic = (WorldTraffic)(((int)s.worldTraffic + 1) % 4);
            list.CheckboxLabeled("LW_Settings_NpcVisitors".Translate(), ref s.npcVisitors, "LW_Settings_NpcVisitorsDesc".Translate());
            list.Label("LW_Settings_Pace".Translate(s.pace.ToStringPercent()), tooltip: "LW_Settings_PaceDesc".Translate());
            s.pace = Mathf.Round(list.Slider(s.pace, 0.25f, 3f) * 20f) / 20f;
            list.Label("LW_Settings_WarBandHours".Translate(Mathf.RoundToInt(s.warBandMaxHours)), tooltip: "LW_Settings_WarBandHoursDesc".Translate());
            s.warBandMaxHours = Mathf.Round(list.Slider(s.warBandMaxHours, 6f, 120f));
            list.Label("LW_Settings_MerchantHours".Translate(Mathf.RoundToInt(s.merchantMaxHours)));
            s.merchantMaxHours = Mathf.Round(list.Slider(s.merchantMaxHours, 6f, 120f));
            // v0.4 X: the experimental followup displays, sorted like the other groups; each description states the
            // experimental, off-by-default status. Display only — the recording behind them never changes with them.
            list.Gap();
            list.Label("LW_Settings_Experimental".Translate());
            Add("LW_Settings_ShowRobberyReports", text => list.CheckboxLabeled(text, ref s.showRobberyReports, "LW_Settings_ShowRobberyReportsDesc".Translate()));
            Add("LW_Settings_ShowRoadHistory", text => list.CheckboxLabeled(text, ref s.showRoadHistory, "LW_Settings_ShowRoadHistoryDesc".Translate()));
            Add("LW_Settings_ShowVisitorRecalls", text => list.CheckboxLabeled(text, ref s.showVisitorRecalls, "LW_Settings_ShowVisitorRecallsDesc".Translate()));
            DrawGroup(rows);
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
            DrawGroup(rows);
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
