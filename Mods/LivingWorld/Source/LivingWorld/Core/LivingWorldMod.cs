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
    public enum WorldOverlayMode : byte { Off, Borders, WarFronts, Trade, Prosperity, Shortage, Faiths }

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
            get => (WorldOverlayMode)Mathf.Clamp(overlayModeRaw, 0, (int)WorldOverlayMode.Faiths);
            set => overlayModeRaw = (int)value;
        }

        /// <summary>A settings file from before the overlay modes has no mode (-1): the old checkbox decides. A value outside the enum is treated the same.</summary>
        internal static int MigrateOverlayMode(int raw, bool showBorders) =>
            raw >= 0 && raw <= (int)WorldOverlayMode.Faiths ? raw : (int)(showBorders ? WorldOverlayMode.Borders : WorldOverlayMode.Off);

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

        /// <summary>
        /// Leaves a save that loads cleanly without the mod: world parties (our own world object class) and our letters
        /// are removed, and this save runs with every subsystem off (other saves keep the player's settings).
        /// Settlement data lives in fields the game ignores without the mod.
        /// </summary>
        public static void PrepareForRemoval()
        {
            if (PreparingForRemoval) return;
            using var removal = new RemovalScope();
            Tributaries.Notify_PartiesLeaving(); // tribute on the road was paid already: it is set down at the colony before the parties go
            int n = 0;
            // Before the parties go: contracts under way end here, not as a band or an envoy lost on the road.
            Invitations.Notify_PreparedForRemoval(LivingWorldComponent.Instance);
            Bridge.Notify_VisitsPreparedForRemoval(LivingWorldComponent.Instance);
            HiredBands.Notify_PreparedForRemoval(LivingWorldComponent.Instance);
            RequestedTraders.Notify_PreparedForRemoval(LivingWorldComponent.Instance); // requested caravans on the road go back to vanilla's queue
            Abroad.Notify_PreparedForRemoval(LivingWorldComponent.Instance); // colonists on a trip (and mercenaries) walk back into the colony
            foreach (WorldParty p in WorldParty.All.ToArray())
            {
                p.Destroy();
                n++;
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
            LivingWorldComponent.Instance.preparedForRemoval = true;
            foreach (Settlement town in Find.WorldObjects.Settlements)
                if (town.GetComponent<CompSettlementLife>() is { } life) life.LastTrade = null;
            Territory.Clear();
            Roads.Notify_PreparedForRemoval();
            Messages.Message("LW_Settings_PreparedRemoval".Translate(n), MessageTypeDefOf.TaskCompletion, historical: false);
        }

        internal static void ReEnable(LivingWorldComponent comp)
        {
            comp.preparedForRemoval = false;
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
            bool economy = s.simulateEconomy;
            list.CheckboxLabeled("LW_Settings_Economy".Translate(), ref s.simulateEconomy, "LW_Settings_EconomyDesc".Translate());
            if (s.simulateEconomy != economy && Current.ProgramState == ProgramState.Playing) WorldOverlay.InvalidateAll(); // the heatmaps need it: drawn afresh either way
            list.CheckboxLabeled("LW_Settings_Diplomacy".Translate(), ref s.simulateDiplomacy, "LW_Settings_DiplomacyDesc".Translate());
            list.CheckboxLabeled("LW_Settings_Warfare".Translate(), ref s.simulateWarfare, "LW_Settings_WarfareDesc".Translate());
            list.CheckboxLabeled("LW_Settings_Conquest".Translate(), ref s.allowConquest, "LW_Settings_ConquestDesc".Translate());
            list.CheckboxLabeled("LW_Settings_Tributaries".Translate(), ref s.tributaries, "LW_Settings_TributariesDesc".Translate());
            list.CheckboxLabeled("LW_Settings_HireBands".Translate(), ref s.hireWarBands, "LW_Settings_HireBandsDesc".Translate());
            list.CheckboxLabeled("LW_Settings_ArmsTrade".Translate(), ref s.armsTrade, "LW_Settings_ArmsTradeDesc".Translate());
            list.CheckboxLabeled("LW_Settings_Sieges".Translate(), ref s.sieges, "LW_Settings_SiegesDesc".Translate());
            list.CheckboxLabeled("LW_Settings_BanditCamps".Translate(), ref s.banditCamps, "LW_Settings_BanditCampsDesc".Translate());
            list.CheckboxLabeled("LW_Settings_ReclaimWars".Translate(), ref s.reclaimWars, "LW_Settings_ReclaimWarsDesc".Translate());
            list.CheckboxLabeled("LW_Settings_Expansion".Translate(), ref s.allowExpansion, "LW_Settings_ExpansionDesc".Translate());
            list.CheckboxLabeled("LW_Settings_FactionsLearn".Translate(), ref s.factionsLearn, "LW_Settings_FactionsLearnDesc".Translate());
            bool hadParties = s.worldParties, hadFigures = s.figures;
            list.CheckboxLabeled("LW_Settings_Parties".Translate(), ref s.worldParties, "LW_Settings_PartiesDesc".Translate());
            list.CheckboxLabeled("LW_Settings_WarBands".Translate(), ref s.raidsAsWarBands, "LW_Settings_WarBandsDesc".Translate());
            list.CheckboxLabeled("LW_Settings_AidFromTowns".Translate(), ref s.aidFromTowns,
                "LW_Settings_AidFromTownsDesc".Translate(Tuning.T.aidShare.ToStringPercent(), Tuning.T.aidReachFoot.ToString("0"), Tuning.T.aidReachAir.ToString("0")));
            list.CheckboxLabeled("LW_Settings_RequestedCaravansWalk".Translate(), ref s.requestedCaravansWalk, "LW_Settings_RequestedCaravansWalkDesc".Translate());
            list.CheckboxLabeled("LW_Settings_ArrivalHolds".Translate(), ref s.arrivalHolds, "LW_Settings_ArrivalHoldsDesc".Translate());
            list.CheckboxLabeled("LW_Settings_Markets".Translate(), ref s.marketPrices, "LW_Settings_MarketsDesc".Translate());
            list.CheckboxLabeled("LW_Settings_Figures".Translate(), ref s.figures, "LW_Settings_FiguresDesc".Translate());
            if ((hadParties && !s.worldParties) || (hadFigures && !s.figures)) Invitations.ObserveSettings();
            list.CheckboxLabeled("LW_Settings_QuestsReadWorld".Translate(), ref s.questsReadWorld, "LW_Settings_QuestsReadWorldDesc".Translate());
            list.CheckboxLabeled("LW_Settings_PurchaseOrders".Translate(), ref s.purchaseOrders, "LW_Settings_PurchaseOrdersDesc".Translate());
            bool borders = s.borders;
            list.CheckboxLabeled("LW_Settings_Borders".Translate(), ref s.borders, "LW_Settings_BordersDesc".Translate());
            if (s.borders != borders) Territory.Notify_BordersSettingChanged();
            bool roads = s.roads;
            list.CheckboxLabeled("LW_Settings_Roads".Translate(), ref s.roads, "LW_Settings_RoadsDesc".Translate());
            if (s.roads != roads) Roads.Notify_RoadsSettingChanged();
            list.CheckboxLabeled("LW_Settings_RoadContracts".Translate(), ref s.roadContracts, "LW_Settings_RoadContractsDesc".Translate());
            list.CheckboxLabeled("LW_Settings_TownMaps".Translate(), ref s.townMaps, "LW_Settings_TownMapsDesc".Translate());
            list.CheckboxLabeled("LW_Settings_FriendsInside".Translate(), ref s.friendsInside,
                "LW_Settings_FriendsInsideDesc".Translate(Tuning.T.friendsPerFigure.ToStringPercent(), Tuning.T.friendsMaxShare.ToStringPercent()));
            list.CheckboxLabeled("LW_Settings_Hostages".Translate(), ref s.hostages, "LW_Settings_HostagesDesc".Translate());
            list.CheckboxLabeled("LW_Settings_Abroad".Translate(), ref s.abroad, "LW_Settings_AbroadDesc".Translate());
            list.CheckboxLabeled("LW_Settings_Bounties".Translate(), ref s.bounties, "LW_Settings_BountiesDesc".Translate());
            list.CheckboxLabeled("LW_Settings_WarDead".Translate(), ref s.warDead, "LW_Settings_WarDeadDesc".Translate());
            list.Gap(6f);
            list.Label("LW_Settings_Dlc".Translate());
            if (ModsConfig.IdeologyActive)
            {
                bool faiths = s.faiths;
                list.CheckboxLabeled("LW_Settings_Faiths".Translate(), ref s.faiths, "LW_Settings_FaithsDesc".Translate());
                if (s.faiths != faiths && Current.ProgramState == ProgramState.Playing) WorldOverlay.InvalidateAll(); // the faiths layer must not keep its colours
            }
            else
            {
                // The part needs its DLC: shown, greyed, and not switchable.
                GUI.color = Color.gray;
                list.Label("LW_Settings_Faiths".Translate() + " (" + "LW_Settings_NeedsDlc".Translate("Ideology") + ")", tooltip: "LW_Settings_FaithsDesc".Translate());
                GUI.color = Color.white;
            }
            if (ModsConfig.BiotechActive)
                list.CheckboxLabeled("LW_Settings_Xenotypes".Translate(), ref s.xenotypes, "LW_Settings_XenotypesDesc".Translate());
            else
            {
                GUI.color = Color.gray;
                list.Label("LW_Settings_Xenotypes".Translate() + " (" + "LW_Settings_NeedsDlc".Translate("Biotech") + ")", tooltip: "LW_Settings_XenotypesDesc".Translate());
                GUI.color = Color.white;
            }
            list.NewColumn();
            list.Label("LW_Settings_Presentation".Translate());
            if (list.ButtonTextLabeled("LW_Settings_Letters".Translate(), ("LW_LetterPolicy_" + s.letterPolicy).Translate()))
                s.letterPolicy = (LetterPolicy)(((int)s.letterPolicy + 1) % 3);
            list.Label("LW_Settings_DigestDays".Translate(s.digestDays));
            s.digestDays = (int)list.Slider(s.digestDays, 1, 15);
            if (list.ButtonTextLabeled("LW_Settings_ShowBorders".Translate(), WorldOverlay.ModeLabel(s.overlayMode, s.overlayMode == WorldOverlayMode.Shortage ? WorldOverlay.ShortageCommodity : null).CapitalizeFirst()))
                Find.WindowStack.Add(new FloatMenu(WorldOverlay.MenuOptions()));
            list.Gap();
            list.Label("LW_Settings_Scale".Translate());
            list.Label("LW_Settings_HistoryYears".Translate(s.historyYears), tooltip: "LW_Settings_HistoryYearsDesc".Translate());
            s.historyYears = (int)list.Slider(s.historyYears, 0, 100);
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
            list.Gap();
            bool perf = s.perfLog;
            list.CheckboxLabeled("LW_Settings_PerfLog".Translate(), ref s.perfLog, "LW_Settings_PerfLogDesc".Translate());
            if (s.perfLog && !perf) StartPerfLog();
            if (PerfLog.FilePath != null)
            {
                Text.Font = GameFont.Tiny;
                list.Label("LW_Settings_PerfLogFile".Translate(PerfLog.FilePath));
                Text.Font = GameFont.Small;
            }
            list.CheckboxLabeled("LW_Settings_RuntimeCompat".Translate(), ref s.runtimeCompatProbe, "LW_Settings_RuntimeCompatRestart".Translate());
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
