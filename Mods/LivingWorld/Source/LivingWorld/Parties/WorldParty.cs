using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text;
using HarmonyLib;
using RimWorld;
using RimWorld.Planet;
using UnityEngine;
using Verse;
using Verse.AI.Group;

namespace LivingWorld
{
    // Mission textures shared by the world renderer and UI. RimWorld loads them on the main thread.
    [StaticConstructorOnStartup]
    internal static class PartyIcons
    {
        internal enum WarIconSet { Iron, Volley, Pack }
        internal enum WarIconRole { Warlord, WarBand, RaidingParty, Raiders }

        internal static readonly Texture2D Bandits = ContentFinder<Texture2D>.Get("LivingWorld/World/Bandits") ?? BaseContent.BadTex;
        internal static readonly Texture2D Courier = ContentFinder<Texture2D>.Get("LivingWorld/World/Courier") ?? BaseContent.BadTex;
        private static readonly Texture2D oldWarBand = ContentFinder<Texture2D>.Get("LivingWorld/World/WarBand", reportFailure: false) ?? BaseContent.BadTex;
        private static readonly Texture2D[][] warIcons =
        {
            new[] { LoadWarIcon("Iron/Warlord"), LoadWarIcon("Iron/WarBand"), LoadWarIcon("Iron/RaidingParty"), LoadWarIcon("Iron/Raiders") },
            new[] { LoadWarIcon("Volley/Warlord"), LoadWarIcon("Volley/WarBand"), LoadWarIcon("Volley/RaidingParty"), LoadWarIcon("Volley/Raiders") },
            new[] { LoadWarIcon("Pack/Warlord"), LoadWarIcon("Pack/WarBand"), LoadWarIcon("Pack/RaidingParty"), LoadWarIcon("Pack/Raiders") }
        };
        // A faction keeps its def for its life, so the pure set rule can be cached by def.
        private static readonly Dictionary<FactionDef, WarIconSet> setCache = new();

        internal static WarIconSet SetFor(Faction faction) => faction?.def == null ? WarIconSet.Iron : SetFor(faction.def);

        internal static WarIconSet SetFor(FactionDef def)
        {
            if (def == null) return WarIconSet.Iron;
            if (!setCache.TryGetValue(def, out WarIconSet set))
            {
                set = def == FactionDefOf.Pirate || def.permanentEnemy ? WarIconSet.Pack
                    : def.techLevel <= TechLevel.Medieval ? WarIconSet.Volley : WarIconSet.Iron;
                setCache.Add(def, set);
            }
            return set;
        }

        internal static Texture2D Icon(WarIconSet set, WarIconRole role) => warIcons[(int)set][(int)role];

        private static Texture2D LoadWarIcon(string file)
        {
            string path = "LivingWorld/World/War/" + file;
            Texture2D icon = ContentFinder<Texture2D>.Get(path, reportFailure: false);
            if (icon != null) return icon;
            LWLog.Warning($"war party icon missing: {path}; using LivingWorld/World/WarBand");
            return oldWarBand;
        }
    }

    public enum PartyPhase : byte { Outbound, Returning }

    /// <summary>
    /// A group travelling the world map: merchants, a war band, settlers, visitors. Moves tile by tile along a path
    /// copied from the world pather (never holds a pooled WorldPath), draws as a faction-tinted icon, and hands its
    /// arrival to its kind's worker. Abstract: strength and cargo are numbers until something touches the player.
    /// </summary>
    public class WorldParty : WorldObject, ITrader, IThingHolder, IThingHolderTickable
    {
        public const int Schema = 1;

        public PartyKindDef kind;
        private string unresolvedKindName;
        public PartyPhase phase;
        public int schemaVersion = Schema;
        /// <summary>World object id of the home settlement.</summary>
        public int originId = -1;
        /// <summary>World object id of the destination (settlement or player map parent); -1 for a bare tile.</summary>
        public int destinationId = -1;
        public PlanetTile destinationTile = PlanetTile.Invalid;
        /// <summary>Fighting strength in raid points.</summary>
        public float strength;
        /// <summary>Goods carried, by commodity index (value units).</summary>
        public float[] cargo = new float[0];
        public float silver;
        /// <summary>An incident that fires when the party reaches the player (raid, trade caravan).</summary>
        public IncidentDef deferredDef;
        public IncidentParms deferredParms;
        public int contextId = -1;
        /// <summary>Garrison strength the home settlement gave up for this party (comes back if it returns unspent).</summary>
        public float strengthPaid;
        /// <summary>&gt;1: forced march (a raid must not take longer than the storyteller allows).</summary>
        public float speedFactor = 1f;
        public string originName;
        public int departedTicks = -1;
        /// <summary>Mission details for kinds that need them (envoys: target faction and mission; settlers: people).</summary>
        public int targetFactionId = -1;
        /// <summary>Silver promised for the mission (mercenary contracts).</summary>
        public int pay;
        /// <summary>Only new mercenary contracts scale help. Trips saved without this flag still give 40.</summary>
        internal bool scaleMercenaryHelp;
        /// <summary>A second faction the mission is about (the colony's call to arms: the enemy).</summary>
        public int secondFactionId = -1;
        public byte mission;
        public float population;
        /// <summary>The record this party works for: a hire contract (the envoy, the war band) or a tribute convoy's tributary record; -1 for none.</summary>
        public int recordId = -1;
        internal CourierLoad courier;
        /// <summary>A war band camped before a town (Sieges): the tick it storms (-1: not camped), the town owner's faction when the siege began, the tick the town's food was last drained to, and the tick the colony's attack on the camp began (-1: no fight open).</summary>
        public int siegeUntilTick = -1, siegeFactionId = -1, siegeDrainTick = -1, siegeEngagedTick = -1;
        /// <summary>A merchant or visitor party waiting at the colony's door while enemies of theirs are on its map (Incidents/ArrivalHolds.cs): where it stands, the tick it gives up and the next recheck (absolute), and the blocking faction as it was last seen.</summary>
        public ArrivalHold holdState;
        internal int sickFrom = -1;
        internal bool greySurvivors;
        internal float sickShare;
        public int holdUntilTick = -1, holdCheckTick = -1, holdBlockerId = -1;
        public string holdBlockerName;
        /// <summary>A colonist abroad on a trip of the colony (Story/Abroad.cs): the tick they reached the town and the tick the stay ends (-1: not there yet), the skill they study, the battle at the town while they were there (the call home), and the war band that was called against (it sends one call).</summary>
        public int lw_abroadSince = -1, lw_abroadUntil = -1;
        public SkillDef lw_abroadSkill;
        /// <summary>The name of that town when the trip set out, for when it is gone.</summary>
        internal string lw_abroadTown;
        public AbroadBattle lw_abroadBattle;
        // Actual battle participants for the outcome text; deliberately unsaved.
        [Unsaved] internal Faction lw_battleAttacker, lw_battleOwner;
        [Unsaved] internal string lw_battleThreat;
        /// <summary>The town threat (Systems/TownThreats.cs) a colonist went home for, in place of a war band; -1 for none.</summary>
        public int lw_threatId = -1;
        public bool lw_calledHome;
        /// <summary>A visit between two towns (Parties/NpcVisits.cs): travellers or pilgrims, never an invitation or an incident's visitors.</summary>
        public bool lw_npcVisit;
        /// <summary>Extra-stop state: 1 available, -1 used (and NpcVisitStop), 0 in an old save with no stop.
        /// Survivors: 0 on the way to the colony, -1 to a refuge, -2 to a second one.</summary>
        public int lw_stopsLeft;
        /// <summary>Derived from the saved allowance, so loading an extra leg preserves its label and cannot allow another stop.</summary>
        internal bool NpcVisitStop => lw_stopsLeft < 0;
        /// <summary>The figure (Figures id) that rides with this war band (People/Riders.cs); -1: none.</summary>
        public int lw_figureId = -1;
        /// <summary>A bandit camp (Parties/Camps.cs): the tick it breaks camp (-1: not camped), the tick the colony's attack on it began (-1: no fight open), the tick it was last told to the colony, the tick it set up.</summary>
        public int campUntilTick = -1, campEngagedTick = -1, campMsgTick = -1, campSeenTick = -1;
        /// <summary>The colony's caravans a bandit camp lets through on their present walk (Parties/Tolls.cs), by id, with the tile the caravan was walking to. Null: not looked at yet (an old save).</summary>
        internal Dictionary<int, int> tollPasses;
        /// <summary>Caravans already told they are strong enough or carry too little on this walk. Only the message is suppressed.</summary>
        internal Dictionary<int, int> tollNotices;
        internal Dictionary<int, Tolls.EmptyLoad> emptyLoads; // only during the approach, never saved
        /// <summary>The people (thingIDNumber) who paid this camp's toll: a caravan with one of them passes for as long as the camp stands. Null: nobody paid.</summary>
        internal List<int> tollPaid;
        /// <summary>The part of silver and cargo collected as tolls, carried with the band even when it moves camp.</summary>
        internal float tollSilver;
        internal float[] tollCargo;

        // Trade with player caravans (merchants only): stock generated on first contact.
        private ThingOwner<Thing> stock;
        private TraderKindDef traderKind;
        private int waitedTicks;
        private const int MaxWaitTicks = GenDate.TicksPerHour * 8;

        // Movement
        private PlanetTile prevTile = PlanetTile.Invalid;
        private PlanetTile nextTile = PlanetTile.Invalid;
        private float costLeft;
        private float costTotal = 1f;
        [Unsaved] private List<PlanetTile> path;
        [Unsaved] private int pathIndex;
        [Unsaved] private bool needsPath = true;
        [Unsaved] private Material cachedMat;
        [Unsaved] private Texture2D cachedMatIcon;
        [Unsaved] private Color cachedMatColor;

        private static int pathRequestsTick = -1;
        private static int pathRequestsThisTick;
        private const int MaxPathRequestsPerTick = 3;
        /// <summary>Stopwatch ticks the tick's path searches have taken so far, and how many parties waited for a path this tick.</summary>
        private static long pathSearchTicksThisTick;
        private static int pathDeferredThisTick;
        /// <summary>Path searches stopped by the time budget, the most parties that waited in one tick, and the slowest tick's search time (diagnostics, tests).</summary>
        public static int StatPathBudgetStops, StatPathQueuePeak;
        public static double StatPathMsPeak;
        /// <summary>The tick on which a test forced the time budget as spent: under the autotest only that tick honours the wall-clock budget, so a loaded test host does not change when parties get their paths.</summary>
        private static int pathBudgetForcedTick = -1;
        private static double PathMsSoFar => pathSearchTicksThisTick * 1000.0 / Stopwatch.Frequency;

        /// <summary>Test seam: the current tick has already spent this many milliseconds (and one request) on path searches.</summary>
        internal static void ForcePathBudgetSpent(double ms)
        {
            pathRequestsTick = pathBudgetForcedTick = Find.TickManager.TicksGame;
            pathRequestsThisTick = 1;
            pathDeferredThisTick = 0;
            pathSearchTicksThisTick = (long)(ms * Stopwatch.Frequency / 1000.0);
        }

        public static readonly List<WorldParty> All = new List<WorldParty>();

        /// <summary>Parties launched since the game started, by kind def name (the traffic metrics line).</summary>
        public static readonly Dictionary<string, int> StatLaunchedBy = new Dictionary<string, int>();

        /// <summary>The tile the party came from on its last step (on arrival: the neighbour it entered its goal's tile from).</summary>
        internal PlanetTile CameFrom => prevTile;
        internal bool CarriesTraderIncident => deferredParms != null && (kind != null ? kind == LWPartyDefOf.LW_Merchants
            : unresolvedKindName == nameof(LWPartyDefOf.LW_Merchants) || deferredParms.traderKind != null);
        private bool CanTravel => !BlocksPreparation && !encounterPending && retryRemovalAt < 0 && LivingWorldComponent.Instance?.CanAllocate == true && kind?.UsableWorker == true;
        public bool Besieging => siegeUntilTick >= 0;
        public bool Camping => campUntilTick >= 0;
        public bool Holding => holdState is ArrivalHold.Waiting or ArrivalHold.SendHome or ArrivalHold.Screening;

        public Settlement Origin => LivingWorldComponent.WorldObjectById(originId) as Settlement;
        public WorldObject Destination => destinationId < 0 ? null : LivingWorldComponent.WorldObjectById(destinationId);

        internal static bool Owned(Settlement town, Faction sender) => town is { Spawned: true, Destroyed: false }
            && sender is { defeated: false } && town.Faction == sender && FactionState.IsSimulated(sender)
            && Find.FactionManager.AllFactionsListForReading.Contains(sender)
            && town.GetComponent<CompSettlementLife>()?.Active == true;

        internal Settlement OwnedOrigin => Origin is { } town && Owned(town, Faction) ? town : null;
        private Settlement ReturnTown => Faction?.IsPlayer == true || kind == LWPartyDefOf.LW_Tribute ? Origin : OwnedOrigin;

        [Unsaved] private int announcedDestination = -1;
        [Unsaved] private Faction announcedDefender, announcedAttacker;

        internal void DiscloseMarch(WorldObject town)
        {
            announcedDestination = town.ID;
            announcedDefender = town.Faction;
            announcedAttacker = Faction;
        }

        internal bool AnnouncedTo(Settlement town) =>
            announcedDestination == town.ID && announcedDefender == town.Faction && announcedAttacker == Faction;

        [Unsaved] internal bool encounterPending = false;
        internal void ResumeCrossing()
        {
            nextTile = PlanetTile.Invalid;
            needsPath = true;
        }

        public PlanetTile GoalTile
        {
            get
            {
                if (phase == PartyPhase.Returning)
                {
                    Settlement home = ReturnTown;
                    return home != null && home.Spawned ? home.Tile : PlanetTile.Invalid;
                }
                if (destinationId >= 0)
                {
                    WorldObject d = Destination;
                    return d != null && d.Spawned ? d.Tile : PlanetTile.Invalid;
                }
                return destinationTile;
            }
        }

        /// <summary>Silver and the goods at their base price per unit.</summary>
        public float CargoValue
        {
            get
            {
                float v = silver;
                for (int i = 0; i < cargo.Length && i < Commodities.Count; i++) v += cargo[i] * Commodities.All[i].silverPerUnit;
                return v;
            }
        }

        internal static bool VisibleOnLayer(WorldObject obj) =>
            obj is { Spawned: true, Destroyed: false, Faction: { Hidden: false, defeated: false }, Tile.Valid: true }
            && obj.Tile.Layer == Find.WorldSelector.SelectedLayer && Find.WorldObjects.Contains(obj)
            && Find.FactionManager.AllFactionsListForReading.Contains(obj.Faction) && !ExpandableWorldObjectsUtility.HiddenByRules(obj);

        // A path is internal movement state. Only public orders, announcements and observable trade or siege
        // supply an endpoint. An unsaved announcement deliberately expires when the world is reloaded.
        internal bool PublicGoal => HasPublicGoal((phase == PartyPhase.Returning ? ReturnTown : Destination) as Settlement, Origin);

        // Movement supplies its own freshly indexed references, including on a click.
        internal bool HasPublicGoal(Settlement town, Settlement source)
        {
            if (kind?.WorkerReady != true || Camps.IsCamp(this) || Camps.IsClearing(this)
                || !VisibleOnLayer(this) || !VisibleOnLayer(town)) return false;
            if (Homeward.Is(this)) return true; // the mark is the point: whoever walks home is seen on the way
            if (courier != null)
            {
                if (phase != PartyPhase.Outbound || Faction.loadID != courier.carrierFactionId) return false;
                return courier.stage switch
                {
                    TripStage.Delivering => town.Faction.loadID == courier.requesterId && (courier.Kin || courier.paid),
                    TripStage.Approaching or TripStage.BringingBack => town.ID == courier.mapParentId
                        && town.Faction.IsPlayer && town.Map?.uniqueID == courier.mapId,
                    _ => false
                };
            }
            if (PlayerEnvoy) return phase == PartyPhase.Returning ? town.Faction.IsPlayer : town.Faction.loadID == targetFactionId;
            if (phase != PartyPhase.Outbound) return false;
            if (town.Faction.IsPlayer) return AnnouncedTo(town);
            if (RaidBands.Is(kind))
            {
                if (!Owned(town, town.Faction) || !Faction.HostileTo(town.Faction)) return false;
                if (HiredBands.ContractOf(this) is { } hire)
                    return hire.hirerId == Faction.loadID && hire.sourceId == originId && hire.targetId == town.ID
                        && hire.enemyId == town.Faction.loadID && Owned(source, Faction) && VisibleOnLayer(source);
                if (Besieging) return town.Faction.loadID == siegeFactionId;
                return AnnouncedTo(town);
            }
            if (NextStop.StopTown(this) == town && (kind == LWPartyDefOf.LW_Merchants || kind == LWPartyDefOf.LW_Visitors))
                return !Faction.HostileTo(town.Faction);
            return kind == LWPartyDefOf.LW_Merchants && Owned(town, town.Faction) && !Faction.HostileTo(town.Faction);
        }

        private bool PublicOrigin => Origin is { } town && VisibleOnLayer(town)
            && (PlayerEnvoy || town.Faction == Faction);

        public override string Label
        {
            get
            {
                if (courier != null && courier.stage != TripStage.Homeward) return Couriers.Label(this);
                if (kind == null) return base.Label;
                if (Camps.IsCamp(this)) return Camps.LabelOf(this);
                if (AnimalsHome.Is(this)) return "LW_HelpAnimals_Label".Translate(AnimalsHome.Who(Passengers));
                if (Homeward.Is(this)) return Homeward.LabelOf(this);
                if (kind == LWPartyDefOf.LW_Settlers)
                {
                    if (mission == Frontier.ScoutMission) return "LW_FrontierScouts".Translate();
                    if (mission == Frontier.ColumnMission) return "LW_FrontierColumn".Translate();
                }
                if (Survivors.Is(this) && originName != null)
                {
                    string road = phase == PartyPhase.Returning && !kind.labelReturning.NullOrEmpty() ? kind.labelReturning : kind.labelOutbound;
                    return road.NullOrEmpty() ? kind.label : road.Formatted(originName.Named("ORIGIN")).Resolve();
                }
                if (!PublicGoal || !PublicOrigin) return kind.label;
                string pattern = phase == PartyPhase.Returning && !kind.labelReturning.NullOrEmpty() ? kind.labelReturning : kind.labelOutbound;
                string label = pattern.NullOrEmpty() ? kind.label : pattern.Formatted((Faction?.Name ?? "?").Named("FACTION"), (originName ?? "?").Named("ORIGIN")).Resolve();
                string stop = NextStop.LabelSuffix(this);
                return stop == null ? label : label + stop;
            }
        }

        public override Texture2D ExpandingIcon
        {
            get
            {
                if (Camps.IsCamp(this)) return PartyIcons.Bandits;
                if (kind == LWPartyDefOf.LW_Merchants && courier is { mode: ReturnMode.Courier, stage: not TripStage.Homeward })
                    return PartyIcons.Courier;
                if (RaidBands.Is(kind) || kind == LWPartyDefOf.LW_Raiders)
                {
                    PartyIcons.WarIconRole role = kind == LWPartyDefOf.LW_RaidingParty ? PartyIcons.WarIconRole.RaidingParty
                        : kind == LWPartyDefOf.LW_Raiders ? PartyIcons.WarIconRole.Raiders
                        : Riders.RiderOf(this) != null ? PartyIcons.WarIconRole.Warlord : PartyIcons.WarIconRole.WarBand;
                    return PartyIcons.Icon(PartyIcons.SetFor(Faction), role);
                }
                return kind?.Icon ?? base.ExpandingIcon;
            }
        }

        public override Material Material
        {
            get
            {
                if (kind == null) return base.Material;
                // Missions can be assigned after launch and a courier can return as an empty merchant.
                Texture2D icon = ExpandingIcon;
                Color c = Tint(BaseWorldColor);
                if (cachedMat == null || cachedMatIcon != icon || cachedMatColor != c)
                {
                    cachedMat = MaterialPool.MatFrom(icon, ShaderDatabase.WorldOverlayTransparentLit, c, WorldMaterials.DynamicObjectRenderQueue);
                    cachedMatIcon = icon;
                    cachedMatColor = c;
                }
                return cachedMat;
            }
        }

        /// <summary>
        /// At the closest zoom the expanding icon fades out and WorldObject.Draw draws Material as a tangential quad whose texture
        /// "up" is Cross(normal, up) = east-west; vanilla close-zoom art is authored for that, our upright expanding-icon PNGs are
        /// not, so the quad takes this compensating angle (-90: a positive rotationAngle turns clockwise on screen). At either exact
        /// pole Cross(normal, up) vanishes and the engine's tangent fallback leaves the orientation undefined, as for every world
        /// object; no compensation is attempted at the poles.
        /// </summary>
        internal const float CloseZoomRotation = -90f;

        private static readonly MaterialPropertyBlock quadPropertyBlock = new MaterialPropertyBlock();

        /// <summary>
        /// WorldObject.Draw with CloseZoomRotation on the tangential quad. The base's propertyBlock is private static, so the same
        /// colour fade goes on our own block: same alpha formula, same shader property, identical rendering.
        /// </summary>
        public override void Draw()
        {
            float averageTileSize = Tile.Layer.AverageTileSize;
            float rawTransitionPct = ExpandableWorldObjectsUtility.RawTransitionPct;
            if (!Tile.LayerDef.isSpace && (bool)Material)
            {
                float num = Rand.RangeSeeded(0f, 0.01f, ID) + def.drawAltitudeOffset;
                if (def.expandingIcon && rawTransitionPct > 0f && !ExpandableWorldObjectsUtility.HiddenByRules(this))
                {
                    Color color = Material.color;
                    float num2 = 1f - rawTransitionPct;
                    quadPropertyBlock.SetColor(ShaderPropertyIDs.Color, new Color(color.r, color.g, color.b, color.a * num2));
                    WorldRendererUtility.DrawQuadTangentialToPlanet(DrawPos, 0.7f * averageTileSize, DrawAltitude + num, Material, CloseZoomRotation, counterClockwise: false, useSkyboxLayer: false, quadPropertyBlock);
                }
                else
                {
                    WorldRendererUtility.DrawQuadTangentialToPlanet(DrawPos, 0.7f * averageTileSize, DrawAltitude + num, Material, CloseZoomRotation);
                }
            }
        }

        public override Color ExpandingIconColor => Tint(BaseWorldColor);

        /// <summary>The faction colour (camp-tinted while camping), before the kind's own tint.</summary>
        private Color BaseWorldColor => Camping ? Camps.TintOf(Faction?.Color ?? Color.white) : Faction?.Color ?? Color.white;

        /// <summary>The kind's own tint on top of the faction colour (a raiding party reuses the war-band glyph, dimmed).
        /// White (the default) leaves the colour untouched.</summary>
        private Color Tint(Color baseColor)
        {
            Color tint = kind?.iconTint ?? Color.white;
            if (tint == Color.white) return baseColor;
            return new Color(baseColor.r * tint.r, baseColor.g * tint.g, baseColor.b * tint.b, baseColor.a * tint.a);
        }
        public override float ExpandingIconPriority => kind?.expandingIconPriority ?? base.ExpandingIconPriority;

        public override Vector3 DrawPos
        {
            get
            {
                var layer = Territory.LayerOf(Tile);
                if (layer == null) return Vector3.zero;
                if (Territory.LayerOf(nextTile) != layer) return base.DrawPos;
                return InterpolatedPosition(layer);
            }
        }

        private Vector3 InterpolatedPosition(PlanetLayer layer)
        {
            Vector3 a = Find.WorldGrid.GetTileCenter(Tile);
            Vector3 b = Find.WorldGrid.GetTileCenter(nextTile);
            float t = costTotal <= 0f ? 0f : 1f - Mathf.Clamp01(costLeft / costTotal);
            return layer.Origin + Vector3.Lerp(a, b, t);
        }

        internal bool MovementNeedsPath => needsPath;
        internal bool MovementCleanupPending => retryRemovalAt >= 0;
        internal bool MovementWaitRecorded => waitedTicks > 0 && waitedTicks < MaxWaitTicks;

        internal bool TryMovementPosition(out Vector3 position)
        {
            position = Vector3.zero;
            if (!Invitations.TryTile(Tile, out var layer)) return false;
            position = Invitations.TryTile(nextTile, out var next) && layer == next
                ? InterpolatedPosition(layer) : layer.Origin + layer.GetTileCenter(Tile);
            return MovementOverlay.Usable(position);
        }

        /// <summary>Creates and spawns a party at its home settlement.</summary>
        public static WorldParty Launch(PartyKindDef kind, Faction faction, Settlement origin, WorldObject destination, PlanetTile? tile = null) =>
            Launch(kind, faction, origin, destination, tile, null);

        internal static WorldParty Launch(PartyKindDef kind, Faction faction, Settlement origin, WorldObject destination, PlanetTile? tile,
            System.Action<WorldParty> beforeSpawn)
        {
            var p = (WorldParty)WorldObjectMaker.MakeWorldObject(LWPartyDefOf.LW_Party);
            p.kind = kind;
            p.SetFaction(faction);
            p.originId = origin?.ID ?? -1;
            p.originName = origin?.Label;
            p.destinationId = destination?.ID ?? -1;
            p.destinationTile = destination?.Tile ?? tile ?? PlanetTile.Invalid;
            p.cargo = new float[Commodities.Count];
            // New peaceful trips get one possible extra stop; old saves load the field as zero.
            if (kind == LWPartyDefOf.LW_Merchants || kind == LWPartyDefOf.LW_Visitors) p.lw_stopsLeft = 1;
            p.departedTicks = Find.TickManager.TicksGame;
            p.Tile = origin?.Tile ?? tile ?? PlanetTile.Invalid;
            beforeSpawn?.Invoke(p);
            // The bridge also constructs parties for the walk back from the colony.
            // Only an outward journey with a real destination leaves a town here.
            if (destination != null && (kind == LWPartyDefOf.LW_Merchants || kind == LWPartyDefOf.LW_Visitors
                || kind?.workerClass == typeof(PartyWorker_WarBand) && destination is Settlement { Faction.IsPlayer: false }))
                PlagueTravel.Depart(p, origin?.GetComponent<CompSettlementLife>());
            Find.WorldObjects.Add(p);
            if (kind != null) StatLaunchedBy[kind.defName] = StatLaunchedBy.TryGetValue(kind.defName, out int n) ? n + 1 : 1;
            return p;
        }

        [Unsaved] private World registeredWorld;
        [Unsaved] private bool transferring, restoringRegistration;
        [Unsaved] private PassengerTransfer arrivingPassengers, pendingRemoval;
        private int retryRemovalAt = -1; // Nonnegative once the arrival worker has finished.
        [Unsaved] private HashSet<(Type cause, string message)> custodyWarnings;
        // The party's own failure count and the tick its next try is due (in-memory only: a reload may start the count again).
        [Unsaved] private int tickFails;
        [Unsaved] private int tickRetryAt = -1;
        private static readonly HashSet<Pawn> transferringPawns = new(ReferenceEqualityComparer.Instance);

        internal enum CustodyBoundary
        {
            BoardDespawned, BoardInserted, DisembarkRemoved, CaravanInserted, BeforeCaravanInsert,
            BeforeWorldRegistration, RemovalNotification
        }

        private void CustodyTest(Pawn pawn, CustodyBoundary boundary) => Testing.PrisonerChecks.CustodyFault?.Invoke(this, pawn, boundary);

        internal static int StatPassengerTransfers;

        private sealed class PassengerTransfer
        {
            internal readonly World World;
            internal readonly ThingOwner Source;
            internal readonly List<(Thing member, Pawn pawn)> Manifest = new();
            internal Exception Failure;
            internal Map Map;
            internal Caravan Stage;
            internal bool StrandingAnnounced;

            internal PassengerTransfer(World world, ThingOwner source)
            {
                StatPassengerTransfers++;
                World = world;
                Source = source;
                if (source == null) return;
                foreach (Thing member in source)
                {
                    if (member is not Pawn && member is not Corpse) continue;
                    Pawn pawn = member is Corpse corpse ? corpse.InnerPawn : (Pawn)member;
                    Manifest.Add((member, pawn));
                    // AddPawn can detach the carried pawn before its carrier has a receiver.
                    for (Pawn carried = pawn?.carryTracker?.CarriedThing as Pawn; carried != null
                        && !Manifest.Any(e => ReferenceEquals(e.pawn, carried)); carried = carried.carryTracker?.CarriedThing as Pawn)
                        Manifest.Add((carried, carried));
                }
            }
        }

        public override void SpawnSetup()
        {
            registeredWorld = Find.World;
            base.SpawnSetup();
            RemovalCleaned = false;
            if (!All.Contains(this)) All.Add(this);
            Couriers.Track(this);
            LivingWorldComponent.Instance?.PartyChanged(this);
            _ = kind?.UsableWorker; // Also prime the read-only visibility check on a paused load.
            needsPath = true;
        }

        public override void Destroy()
        {
            if (Destroyed) return;
            GuardRemoval();
            if (transferring || restoringRegistration) throw CustodyFailure("reentrant removal", null, null);
            // Vanilla calls PostRemove before setting Destroyed.
            if (!Spawned) CleanupRemoval();
            base.Destroy();
        }

        public override void PostRemove() => CleanupRemoval(postRemove: true);

        internal bool RemovalCleaned { get; private set; }

        internal void CleanupRemoval() => CleanupRemoval(postRemove: false);

        private Exception RestoreRegistration(World world, Exception failure)
        {
            if (!restoringRegistration && registeredWorld == world && world == Find.World && !Destroyed && !Registered(world, this))
            {
                restoringRegistration = true;
                try { Attempt(() => world.worldObjects.Add(this), ref failure); }
                finally { restoringRegistration = false; }
                if (Registered(world, this))
                {
                    if (!All.Contains(this)) All.Add(this);
                    Couriers.Track(this);
                    LivingWorldComponent.Instance?.PartyChanged(this);
                }
            }
            return failure is CustodyException ? failure : CustodyFailure("removal", null, failure);
        }

        private void CleanupRemoval(bool postRemove)
        {
            if (RemovalCleaned) return;
            World world = registeredWorld ?? Find.World;
            if (transferring || restoringRegistration)
                throw RestoreRegistration(world, CustodyFailure("reentrant removal", null, null));
            try { GuardRemoval(); }
            catch (CustodyException ex) { throw RestoreRegistration(world, ex); }
            PassengerTransfer transfer = pendingRemoval ??= arrivingPassengers ?? new PassengerTransfer(world, stock);
            if (transfer != arrivingPassengers) { transfer.Failure = null; transfer.Map = null; }
            transferring = true;
            try
            {
                Mourners.Notify_PartyRemoved(this);
                if (courier != null && !Couriers.Removing(this)) throw CustodyFailure("courier removal", null, null);
                if (transfer.Manifest.Count > 0)
                {
                    Map here = Faction == Faction.OfPlayer && world == Find.World
                        ? Find.Maps.FirstOrDefault(m => m.Tile == Tile && ValidHome(world, m)) : null;
                    if (here != transfer.Map && LiveMap(world, here)) Attempt(() => Disembark(transfer, here), ref transfer.Failure);
                    Attempt(() => Release(transfer), ref transfer.Failure);
                }
                if (HasPassengerStock || Unpaid || BlocksPreparation || transfer.Manifest.Any(x => x.pawn != null && !HasCustody(world, x.pawn)))
                {
                    FinishTransfer(transfer, "removal", releasing: true);
                    GuardRemoval();
                }
                All.Remove(this);
                LivingWorldComponent.Instance?.PartyChanged(this, removed: true);
                if (postRemove) Attempt(base.PostRemove, ref transfer.Failure);
                if (Testing.PrisonerChecks.CustodyFault is { } fault)
                    Attempt(() => fault(this, transfer.Manifest.FirstOrDefault().pawn, CustodyBoundary.RemovalNotification), ref transfer.Failure);
                Attempt(() => HiredBands.Notify_PartyRemoved(this), ref transfer.Failure);
                Attempt(() => Homeward.Notify_PartyRemoved(this), ref transfer.Failure);
                Attempt(() => ArrivalHolds.Notify_PartyRemoved(this), ref transfer.Failure);
                Attempt(() => HospitalityCompat.NotifyInvitationPartyRemoved(this), ref transfer.Failure);
                if (Testing.AutoTest.Active && deferredParms != null && kind == LWPartyDefOf.LW_WarBand)
                    Attempt(() => LWLog.Message($"[bridge] {Label} removed before reaching the colony (phase {phase}, tile {Tile}, path {(nextTile.Valid ? "ok" : "none")})"), ref transfer.Failure);
                for (int i = (stock?.Count ?? 0) - 1; i >= 0; i--)
                {
                    if (i >= stock.Count) continue;
                    Thing item = stock[i];
                    if (item is not Pawn && item is not Corpse && Owns(stock, item)) Attempt(() => item.Destroy(), ref transfer.Failure);
                }
                FinishTransfer(transfer, "removal", releasing: true);
                GuardRemoval();
                if (postRemove && Registered(world, this))
                    throw CustodyFailure("removal", null, transfer.Failure);
                Couriers.Untrack(this);
                if (Survivors.Is(this) || Wards.Is(this)) Survivors.ClearKeptPassengers(transfer.Manifest.Select(x => x.pawn));
                Wards.Notify_PartyRemoved(this);
                if (Camps.IsCamp(this)) Camps.CampGone(this);
                RemovalCleaned = true;
                pendingRemoval = null;
            }
            catch (Exception failure) { throw RestoreRegistration(world, failure); }
            finally { transferring = false; }
        }

        private bool HasPassengerStock
        {
            get
            {
                if (stock != null)
                    for (int i = 0; i < stock.Count; i++)
                        if (stock[i] is Pawn or Corpse) return true;
                return false;
            }
        }

        private bool HasFreight
        {
            get
            {
                if (stock != null)
                    for (int i = 0; i < stock.Count; i++)
                        if (stock[i] is not (Pawn or Corpse)) return true;
                return false;
            }
        }

        public bool ShouldTickContents => !HasPassengerStock;

        [Unsaved] private bool duplicatePassenger;
        internal bool PlayerEnvoy => kind != null && kind == LWPartyDefOf.LW_Envoy && Faction?.IsPlayer == true;
        private bool Unpaid => PlayerEnvoy && silver > 0;
        [Unsaved] private bool settling;
        internal bool AwaitingPayment => PlayerEnvoy && silver > 0 && retryRemovalAt >= 0;
        internal bool CarryingBody => stock != null && stock.Any(t => t is Corpse);
        internal bool PaidTribute => (kind != null && kind == LWPartyDefOf.LW_Tribute || unresolvedKindName == nameof(LWPartyDefOf.LW_Tribute))
            && (silver > 0 || cargo?.Any(units => units > 0) == true);
        /// <summary>Someone walking home, also when the party's kind is missing or broken (another mod, an old def).</summary>
        internal bool Walker => Homeward.Is(this) || kind == null && unresolvedKindName == nameof(LWPartyDefOf.LW_Homeward);
        internal bool BlocksPreparation => duplicatePassenger || HasPassengerStock && (courier != null || HasFreight || kind?.UsableWorker != true && !Walker || Faction == null)
            || silver > 0 && (Faction == null && (kind == null || kind == LWPartyDefOf.LW_Envoy)
                || kind?.UsableWorker != true && (Faction?.IsPlayer == true || unresolvedKindName == nameof(LWPartyDefOf.LW_Envoy)));
        // An interrupted courier removal also leaves a pending transfer, but its load
        // needs administrative placement by Couriers, never a passenger Disband.
        internal bool NeedsRecovery => HasPassengerStock || courier == null && pendingRemoval != null;

        internal void CheckPassengerIds()
        {
            duplicatePassenger = false;
            if (!HasPassengerStock) return;
            if (HasFreight) Log.WarningOnce("[LivingWorld] " + "LW_Audit_Mixed".Translate(ID.Named("PARTY")), Gen.HashCombineInt(0x4c575830, ID));
            var transfer = new PassengerTransfer(Find.World, stock);
            foreach (var (_, held) in transfer.Manifest)
            {
                if (held == null) continue;
                foreach (var other in Find.WorldPawns.AllPawnsAliveOrDead)
                    if (other.thingIDNumber == held.thingIDNumber && !ReferenceEquals(other, held))
                    {
                        duplicatePassenger = true;
                        Log.WarningOnce("[LivingWorld] " + "LW_Audit_Duplicate".Translate(ID.Named("PARTY"), held.thingIDNumber.Named("ID")),
                            Gen.HashCombineInt(ID, held.thingIDNumber));
                        break;
                    }
            }
        }

        private void GuardRemoval()
        {
            if (settling || BlocksPreparation || Unpaid) throw CustodyFailure("protected property", null, null);
        }

        private static bool ValidHome(World world, Map map) => LiveMap(world, map) && map.IsPlayerHome
            && map.Parent is { } parent && parent.Faction?.IsPlayer == true && parent.Map == map && parent.Tile == map.Tile;

        internal Map PlayerHome()
        {
            World world = registeredWorld ?? Find.World;
            if (world == null || world != Find.World) return null;
            if (Origin is { } origin && origin.Map is Map first && first.Parent == origin && ValidHome(world, first)) return first;
            foreach (Map map in Find.Maps)
                if (ValidHome(world, map) && map.Tile.Valid && map.Tile.Layer?.IsRootSurface == true) return map;
            return null;
        }

        [Unsaved] private Caravan passengerStage;
        private bool CanPay(Caravan c) => LiveWorldObject(registeredWorld, c) && registeredWorld == Find.World
            && c.Faction?.IsPlayer == true && c.IsPlayerControlled && c.PawnsListForReading.Any(Receiver);

        private static bool Receiver(Pawn p) => !p.Dead && p.inventory?.innerContainer != null;

        private Caravan PaymentCaravan()
        {
            if (CanPay(passengerStage)) return passengerStage;
            if (CanPay(pendingRemoval?.Stage)) return pendingRemoval.Stage;
            if (CanPay(arrivingPassengers?.Stage)) return arrivingPassengers.Stage;
            return Find.WorldObjects.Caravans.Where(CanPay).OrderByDescending(c => c.Tile == Tile).ThenBy(c => c.ID).FirstOrDefault();
        }

        internal bool HasReceiver => PlayerHome() != null || PaymentCaravan() != null
            || Passengers.Any(p => !p.Dead && p.Faction?.IsPlayer == true && Receiver(p))
                && Invitations.TrySurfaceTile(Tile, out _) && Tile.LayerDef.canFormCaravans && Find.World.pathGrid.Passable(Tile);

        private void ScheduleRecovery()
        {
            if (!Destroyed && retryRemovalAt <= Find.TickManager.TicksGame)
                retryRemovalAt = Find.TickManager.TicksGame + GenDate.TicksPerHour;
        }

        internal bool TrySettleBalance(out Thing delivered)
        {
            delivered = null;
            if (settling) return false;
            if (silver <= 0) return true;
            if (!PlayerEnvoy || BlocksPreparation || registeredWorld != Find.World || !Spawned) return false;
            settling = true;
            try { return PayBalance(out delivered); }
            finally { settling = false; }
        }

        private bool PayBalance(out Thing delivered)
        {
            delivered = null;
            int before = Mathf.RoundToInt(silver);
            bool complete = false;
            try
            {
                Map home = PlayerHome();
                if (home != null) TryPlaceSilver(home, out delivered);
                else
                {
                    Caravan receiver = PaymentCaravan();
                    if (receiver == null && HasPassengerStock)
                    {
                        ReleaseToWorld();
                        receiver = PaymentCaravan();
                    }
                    while (silver >= 1 && CanPay(receiver))
                    {
                        Thing coins = ThingMaker.MakeThing(ThingDefOf.Silver);
                        int offered = coins.stackCount = Math.Min(Mathf.RoundToInt(silver), coins.def.stackLimit);
                        var candidates = receiver.PawnsListForReading.Where(Receiver).ToList();
                        Pawn pawn = CaravanInventoryUtility.FindPawnToMoveInventoryTo(coins, candidates, null);
                        if (pawn == null || !CanPay(receiver) || !receiver.PawnsListForReading.Contains(pawn)) break;
                        ThingOwner inventory = pawn.inventory.innerContainer;
                        bool accepted;
                        int received = 0;
                        try { accepted = inventory.TryAdd(coins, canMergeWithExistingStacks: false); }
                        finally
                        {
                            if (Owns(inventory, coins) && pawn.inventory?.innerContainer == inventory && CanPay(receiver)
                                && receiver.PawnsListForReading.Contains(pawn))
                            {
                                received = Math.Min(offered, coins.stackCount);
                                silver -= received;
                                delivered = coins;
                            }
                        }
                        if (!accepted || received != offered) break;
                    }
                }
                complete = silver <= 0;
                return complete;
            }
            finally
            {
                if (!complete) ScheduleRecovery();
                int paid = before - Mathf.RoundToInt(silver);
                if (paid > 0) MessageLines.Send("LW_Audit_Paid".Translate(LabelCap.Named("PARTY"), paid.Named("SILVER")), MessageTypeDefOf.PositiveEvent);
                if (Unpaid) Log.WarningOnce("[LivingWorld] " + "LW_Audit_Held".Translate(ID.Named("PARTY"), silver.Named("SILVER")),
                    Gen.HashCombineInt(ID, Mathf.RoundToInt(silver)));
            }
        }

        private static bool StockOwns(ThingOwner source, Thing member, Pawn pawn) => Owns(source, pawn)
            || member is Corpse corpse && Owns(source, corpse) && Owns(corpse.GetDirectlyHeldThings(), pawn);

        private static bool Owns(ThingOwner owner, Thing thing)
        {
            if (owner == null || thing == null || !ReferenceEquals(thing.holdingOwner, owner)) return false;
            int index = owner.IndexOf(thing);
            return index >= 0 && ReferenceEquals(owner[index], thing);
        }

        private static bool Registered(World world, WorldObject obj) => obj != null && world?.worldObjects.Contains(obj) == true;

        private static bool LiveWorldObject(World world, WorldObject obj) => Registered(world, obj) && !obj.Destroyed;

        private static readonly HashSet<Map> deinitializingMaps = new(ReferenceEqualityComparer.Instance);

        [HarmonyPatch(typeof(Game), nameof(Game.DeinitAndRemoveMap))]
        private static class MarkMapDeinitializing
        {
            private static void Prefix(Map map, out Map __state) => __state = map != null && deinitializingMaps.Add(map) ? map : null;

            private static void Finalizer(Map __state)
            {
                if (__state != null) deinitializingMaps.Remove(__state);
            }
        }

        private static bool LiveMap(World world, Map map) => world != null && world == Find.World && map != null
            && !deinitializingMaps.Contains(map) && Find.Maps.Contains(map)
            && (map.Parent == null || LiveWorldObject(world, map.Parent));

        private static bool MapOwns(World world, Map map, Thing thing) => LiveMap(world, map) && thing.Spawned && thing.Map == map
            && Owns(map.GetDirectlyHeldThings(), thing) && thing.Position.InBounds(map)
            && map.thingGrid.ThingsListAtFast(thing.Position).Any(t => ReferenceEquals(t, thing))
            && map.listerThings.ThingsOfDef(thing.def).Any(t => ReferenceEquals(t, thing))
            && (thing is not Pawn pawn || !pawn.mindState.Active || map.mapPawns.AllPawnsSpawned.Any(p => ReferenceEquals(p, pawn)));

        private static bool HasPhysicalCustody(World world, Thing thing, int depth = 0)
        {
            if (depth >= 128 || !CanKeep(thing)) return false;
            if (thing.Spawned) return world == Find.World && MapOwns(world, thing.Map, thing);
            return Owns(thing.holdingOwner, thing)
                ? HasLiveHolder(world, thing.holdingOwner.Owner, depth + 1)
                : depth > 0 && thing is Pawn anchor && InRegistry(world, anchor);
        }

        private static bool HasLiveHolder(World world, IThingHolder holder, int depth, bool direct = true) => depth < 128 && holder switch
        {
            WorldObject obj => LiveWorldObject(world, obj),
            Map map => !direct && LiveMap(world, map),
            Thing parent => HasPhysicalCustody(world, parent, depth + 1),
            ThingComp comp => HasPhysicalCustody(world, comp.parent, depth + 1),
            MapComponent component => LiveMap(world, component.map) && component.map.components.Contains(component),
            WorldComponent component => component.world == world && world.components.Contains(component),
            World owner => owner == world,
            null => false,
            _ => HasLiveHolder(world, holder.ParentHolder, depth + 1, direct: false)
        };

        private static bool InRegistry(World world, Pawn pawn) => world?.worldPawns.Contains(pawn) == true
            && world.worldPawns.AllPawnsAliveOrDead.Any(p => ReferenceEquals(p, pawn));

        private static bool HasCustody(World world, Pawn pawn)
        {
            bool registered = InRegistry(world, pawn);
            bool physical = HasPhysicalCustody(world, pawn);
            if (pawn.holdingOwner?.Owner is Caravan) return registered && physical;
            return pawn.Dead ? registered || physical : registered != physical;
        }

        // Vanilla marks a dead pawn destroyed even while a corpse or WorldPawns still owns it.
        private static bool CanKeep(Thing thing) => !thing.Destroyed || thing is Pawn { Dead: true, Discarded: false };

        private static bool CanReceive(World world, Thing thing) => world != null && world == Find.World
            && CanKeep(thing) && !thing.Spawned && thing.holdingOwner == null
            && (thing is not Pawn pawn || !world.worldPawns.Contains(pawn));

        private static Exception Combine(Exception first, Exception next) => first == null ? next : new AggregateException(first, next);

        private static void Attempt(Action action, ref Exception failure)
        {
            try { action(); }
            catch (Exception ex) { failure = Combine(failure, ex); }
        }

        private sealed class CustodyException(string message, Exception cause) : InvalidOperationException(message, cause);

        private CustodyException CustodyFailure(string operation, Pawn pawn, Exception failure) =>
            new($"[LivingWorld] {operation} could not complete custody for pawn {pawn?.thingIDNumber} (party {ID}).", failure);

        private void ReportCustodyFailure(string operation, Exception failure)
        {
            if (failure == null) return;
            foreach (Exception cause in new AggregateException(failure).Flatten().InnerExceptions.Select(e => e.GetBaseException()))
                if ((custodyWarnings ??= new()).Add((cause.GetType(), cause.Message)))
                    Log.Warning($"[LivingWorld] {operation} for party {ID}: {cause}");
        }

        private void PassToRegistry(World world, Pawn pawn, Caravan stage, ref Exception failure)
        {
            if (duplicatePassenger || world != Find.World || (stage == null ? !CanReceive(world, pawn) : world.worldPawns.Contains(pawn))) return;
            bool attempted = false;
            Attempt(() =>
            {
                if (stage == null) CustodyTest(pawn, CustodyBoundary.BeforeWorldRegistration);
                if (stage == null ? !CanReceive(world, pawn) : !LiveWorldObject(world, stage) || !Owns(stage.GetDirectlyHeldThings(), pawn)) return;
                attempted = true;
                bool protect = stage == null && !pawn.Dead && pawn.Faction?.IsPlayer == true;
                bool previous = pawn.teleporting;
                if (protect) pawn.teleporting = true;
                try { world.worldPawns.PassToWorld(pawn, stage == null && (!Walker || Homeward.TripOf(pawn)?.kept == true) ? PawnDiscardDecideMode.KeepForever : PawnDiscardDecideMode.Decide); }
                finally
                {
                    pawn.teleporting = previous;
                    if (protect && InRegistry(world, pawn))
                        Log.WarningOnce($"[LivingWorld] Party {ID} retained colonist {pawn.thingIDNumber} in world pawns.",
                            Gen.HashCombineInt(0x4C575243, pawn.thingIDNumber));
                }
            }, ref failure);
            if (attempted && !pawn.Dead && pawn.holdingOwner?.Owner is not Caravan && HasPhysicalCustody(world, pawn) && InRegistry(world, pawn))
                Attempt(() => world.worldPawns.RemovePawn(pawn), ref failure);
        }

        /// <summary>A colonist travels with this party. True means they are in its stock.</summary>
        public bool Board(Pawn p)
        {
            World world = registeredWorld;
            if (HasFreight || BlocksPreparation || p == null || p.Dead || p.Discarded || transferring || pendingRemoval != null || world != Find.World
                || !LiveWorldObject(world, this) || !transferringPawns.Add(p)) return false;
            transferring = true;
            try
            {
                Map map = p.Spawned ? p.Map : null;
                IntVec3 cell = p.Position;
                if (!MapOwns(world, map, p) && !CanReceive(world, p)) return false;
                stock ??= new ThingOwner<Thing>(this);
                ThingOwner source = stock;
                Exception failure = null;
                Attempt(() =>
                {
                    if (p.Spawned && p.carryTracker?.CarriedThing != null)
                        p.carryTracker.TryDropCarriedThing(cell, ThingPlaceMode.Near, out _);
                    if (MapOwns(world, map, p) || CanReceive(world, p))
                        p.GetLord()?.Notify_PawnLost(p, PawnLostCondition.ExitedMap);
                    if (world != Find.World || !LiveWorldObject(world, this) || p.Dead) return;
                    if (MapOwns(world, map, p) && p.Position == cell)
                    {
                        p.DeSpawn();
                        CustodyTest(p, CustodyBoundary.BoardDespawned);
                    }
                    if (!CanReceive(world, p) || p.Dead || !LiveWorldObject(world, this)) return;
                    if (!source.TryAdd(p, canMergeWithExistingStacks: false))
                        throw new InvalidOperationException("Party stock refused the passenger.");
                    CustodyTest(p, CustodyBoundary.BoardInserted);
                }, ref failure);
                if (Owns(source, p) && InRegistry(world, p)) Attempt(() => source.Remove(p), ref failure);
                if (!HasCustody(world, p))
                {
                    failure ??= new InvalidOperationException("Boarding left the passenger without a receiver.");
                    FinishInterruptedSpawn(world, map, p, ref failure);
                    if (CanReceive(world, p) && !p.Dead && LiveMap(world, map) && cell.InBounds(map) && cell.Standable(map))
                    {
                        Attempt(() => GenSpawn.Spawn(p, cell, map), ref failure);
                        FinishInterruptedSpawn(world, map, p, ref failure);
                    }
                    if (LiveWorldObject(world, this) && CanReceive(world, p))
                        Attempt(() => source.TryAdd(p, canMergeWithExistingStacks: false), ref failure);
                    PassToRegistry(world, p, null, ref failure);
                    if (!HasCustody(world, p)) throw CustodyFailure("boarding", p, failure);
                }
                ReportCustodyFailure("boarding", failure);
                return LiveWorldObject(world, this) && Owns(source, p) && !p.Spawned && !p.Dead && !InRegistry(world, p);
            }
            finally
            {
                transferringPawns.Remove(p);
                transferring = false;
            }
        }

        public IEnumerable<Pawn> Passengers => stock == null ? Enumerable.Empty<Pawn>() : stock.OfType<Pawn>();

        /// <summary>The colonists (or their bodies) walk in from the map's edge. Returns the living who did.</summary>
        public List<Pawn> Disembark(Map map) => Disembark(map, null);

        /// <summary>As <see cref="Disembark(Map)"/>, and <paramref name="guests"/> walk in with them although they are of another people.</summary>
        internal List<Pawn> Disembark(Map map, ICollection<Pawn> guests)
        {
            World world = registeredWorld ?? Find.World;
            if (BlocksPreparation || Unpaid || transferring || pendingRemoval != null || !HasPassengerStock || !LiveMap(world, map)) return new();
            PassengerTransfer transfer = arrivingPassengers ?? new PassengerTransfer(world, stock);
            transferring = true;
            try
            {
                Disembark(transfer, map, guests);
                if (arrivingPassengers == null) FinishTransfer(transfer, "disembark", releasing: false);
                return transfer.Manifest.Where(e => e.member is Pawn pawn && !pawn.Dead && MapOwns(world, map, pawn))
                    .Select(e => e.pawn).ToList();
            }
            finally { transferring = false; }
        }

        private void Disembark(PassengerTransfer transfer, Map map, ICollection<Pawn> guests = null)
        {
            transfer.Map = map;
            bool Kept(Thing member, Pawn pawn) => member is Pawn && pawn.Faction != Faction.OfPlayer && guests?.Contains(pawn) != true;
            foreach (var (member, pawn) in transfer.Manifest)
            {
                if (pawn == null || !Owns(transfer.Source, member)) continue;
                bool triedSpawn = false;
                Attempt(() =>
                {
                    if (!LiveMap(transfer.World, map) || Kept(member, pawn)) return;
                    if (!RCellFinder.TryFindRandomPawnEntryCell(out IntVec3 cell, map, CellFinder.EdgeRoadChance_Neutral)
                        && !CellFinder.TryFindRandomEdgeCellWith(c => c.Standable(map) && !c.Fogged(map), map, CellFinder.EdgeRoadChance_Neutral, out cell))
                        cell = CellFinder.RandomClosewalkCellNear(map.Center, map, 10);
                    if (!LiveMap(transfer.World, map) || !Owns(transfer.Source, member) || !StockOwns(transfer.Source, member, pawn)
                        || Kept(member, pawn)) return;
                    if (!transfer.Source.Remove(member)) throw new InvalidOperationException("Party stock refused to release the passenger.");
                    CustodyTest(pawn, CustodyBoundary.DisembarkRemoved);
                    if (!CanReceive(transfer.World, member) || !LiveMap(transfer.World, map)) return;
                    triedSpawn = true;
                    GenSpawn.Spawn(member, cell, map);
                }, ref transfer.Failure);
                if (triedSpawn) FinishInterruptedSpawn(transfer.World, map, member, ref transfer.Failure);
                if (member is Corpse body && CanReceive(transfer.World, body))
                    Attempt(() => transfer.Source.TryAdd(body, false), ref transfer.Failure);
            }
        }

        private static void FinishInterruptedSpawn(World world, Map map, Thing thing, ref Exception failure)
        {
            if (world == Find.World && thing.Spawned && thing.Map == map && !MapOwns(world, map, thing)
                && (thing.holdingOwner == null || Owns(map.GetDirectlyHeldThings(), thing)))
                Attempt(() => thing.DeSpawn(), ref failure);
        }

        /// <summary>Hands passengers to a vanilla caravan or the world registry, retaining failed transfers for retry.</summary>
        public void ReleaseToWorld()
        {
            if (BlocksPreparation) throw CustodyFailure("quarantined release", null, null);
            if (transferring || (pendingRemoval == null && !HasPassengerStock)) return;
            PassengerTransfer transfer = pendingRemoval ??= new PassengerTransfer(registeredWorld ?? Find.World, stock);
            transfer.Failure = null;
            transferring = true;
            try
            {
                Attempt(() => Release(transfer), ref transfer.Failure);
                FinishTransfer(transfer, "release", releasing: true);
                pendingRemoval = null;
            }
            finally { transferring = false; }
        }

        private void Release(PassengerTransfer transfer)
        {
            World world = transfer.World;
            if (world != Find.World) return;
            PlanetTile at = Tile.Valid ? Tile : Origin?.Tile ?? PlanetTile.Invalid;
            bool canForm = Invitations.TrySurfaceTile(at, out _) && at.LayerDef.canFormCaravans && world.pathGrid.Passable(at);
            foreach (var (member, pawn) in transfer.Manifest)
            {
                if (pawn == null) continue;
                // WorldPawns owns the dead pawn's deep save, never the body or its equipment.
                if (member is Corpse) continue;
                if (Owns(transfer.Source, pawn)) Attempt(() => transfer.Source.Remove(pawn), ref transfer.Failure);
                if (canForm && member is Pawn && !pawn.Dead && pawn.Faction == Faction.OfPlayer && CanReceive(world, pawn))
                    TryCaravan(transfer, pawn, at);
                Caravan receiver = Owns(transfer.Stage?.GetDirectlyHeldThings(), pawn) ? transfer.Stage : null;
                if (receiver == null && member is Pawn && pawn is { Dead: false } && pawn.Faction?.IsPlayer == true)
                    RecoverPassenger(transfer, member, pawn);
                else PassToRegistry(world, pawn, receiver, ref transfer.Failure);
            }
        }

        private void TryCaravan(PassengerTransfer transfer, Pawn pawn, PlanetTile at)
        {
            World world = transfer.World;
            Attempt(() =>
            {
                if (transfer.Stage == null || !LiveWorldObject(world, transfer.Stage))
                {
                    transfer.Stage = (Caravan)WorldObjectMaker.MakeWorldObject(WorldObjectDefOf.Caravan);
                    transfer.Stage.Tile = at;
                    transfer.Stage.SetFaction(Faction.OfPlayer);
                    transfer.Stage.SetUniqueId(Find.UniqueIDsManager.GetNextCaravanID());
                    world.worldObjects.Add(transfer.Stage);
                }
                Caravan stage = transfer.Stage;
                if (!LiveWorldObject(world, stage) || stage.Tile != at || stage.Faction != Faction.OfPlayer) return;
                CustodyTest(pawn, CustodyBoundary.BeforeCaravanInsert);
                if (!CanReceive(world, pawn) || !LiveWorldObject(world, stage) || stage.Tile != at || stage.Faction != Faction.OfPlayer) return;
                if (pawn.carryTracker?.CarriedThing is Pawn carried && !transfer.Manifest.Any(e => ReferenceEquals(e.pawn, carried))) return;
                stage.AddPawn(pawn, addCarriedPawnToWorldPawnsIfAny: false);
                if (Owns(stage.GetDirectlyHeldThings(), pawn)) CustodyTest(pawn, CustodyBoundary.CaravanInserted);
            }, ref transfer.Failure);
        }

        private void RecoverPassenger(PassengerTransfer transfer, Thing member, Pawn pawn, bool allowRegistry = true)
        {
            World world = transfer.World;
            ThingOwner source = transfer.Source;
            ThingOwner caravanPawns = transfer.Stage?.GetDirectlyHeldThings();
            if (Owns(caravanPawns, pawn) && !HasCustody(world, pawn))
                Attempt(() => caravanPawns.Remove(pawn), ref transfer.Failure);
            if (member is Corpse corpse)
            {
                if (CanReceive(world, corpse) && Owns(corpse.GetDirectlyHeldThings(), pawn))
                    Attempt(() => source.TryAdd(corpse, canMergeWithExistingStacks: false), ref transfer.Failure);
                return;
            }
            if (StockOwns(source, member, pawn) || HasCustody(world, pawn)) return;

            transfer.Failure ??= new InvalidOperationException("A passenger's receiver did not retain custody.");
            if (CanReceive(world, pawn))
                Attempt(() => source.TryAdd(pawn, canMergeWithExistingStacks: false), ref transfer.Failure);
            if (allowRegistry) PassToRegistry(world, pawn, null, ref transfer.Failure);
        }

        private void FinishTransfer(PassengerTransfer transfer, string operation, bool releasing)
        {
            World world = transfer.World;
            Caravan stage = transfer.Stage;
            if (LiveWorldObject(world, stage) && stage.GetDirectlyHeldThings().Count != 0)
                FinishCaravan(transfer);
            foreach (var (member, pawn) in transfer.Manifest)
            {
                if (pawn != null) RecoverPassenger(transfer, member, pawn);
            }
            if (Registered(world, stage) && stage.GetDirectlyHeldThings().Count == 0)
                Attempt(stage.Destroy, ref transfer.Failure);

            ReportCustodyFailure(operation, transfer.Failure);
            // Any preceding receiver callback can invalidate an earlier handoff.
            foreach (var (member, pawn) in transfer.Manifest)
            {
                if (member is Corpse body && (pawn == null || !Owns(body.GetDirectlyHeldThings(), pawn)
                    || !(MapOwns(world, body.Map, body) || !releasing && Owns(transfer.Source, body))))
                    throw CustodyFailure(operation, pawn, transfer.Failure);
                if (pawn != null && !HasCustody(world, pawn)) throw CustodyFailure(operation, pawn, transfer.Failure);
            }
            if (Registered(world, stage) && (!LiveWorldObject(world, stage) || stage.PawnsListForReading.Count == 0
                || stage.PawnsListForReading.Any(p => !Owns(stage.GetDirectlyHeldThings(), p) || !InRegistry(world, p))))
                throw CustodyFailure($"caravan {stage.ID} finalization", null, transfer.Failure);
            if (releasing && HasPassengerStock) throw CustodyFailure(operation, null, transfer.Failure);
        }

        private void FinishCaravan(PassengerTransfer transfer)
        {
            Caravan stage = transfer.Stage;
            passengerStage = stage;
            if (!transfer.StrandingAnnounced) Attempt(() => stage.Name = CaravanNameGenerator.GenerateCaravanName(stage), ref transfer.Failure);
            Pawn passenger = stage.PawnsListForReading.FirstOrDefault(p => HasCustody(transfer.World, p));
            if (passenger != null && !transfer.StrandingAnnounced)
            {
                transfer.StrandingAnnounced = true;
                bool animals = AnimalsHome.Is(this);
                Attempt(() => Find.LetterStack.ReceiveLetter(animals ? "LW_HelpAnimals_StrandedLabel".Translate(AnimalsHome.Who(stage.PawnsListForReading, capital: true)) : "LW_PartyStrandedLabel".Translate(),
                    animals ? "LW_HelpAnimals_StrandedText".Translate(AnimalsHome.Who(stage.PawnsListForReading)) : "LW_PartyStrandedText".Translate(passenger.Named("PAWN")), LetterDefOf.NeutralEvent, stage), ref transfer.Failure);
            }
        }

        public void TurnBack()
        {
            if (phase == PartyPhase.Returning || ReturnTown == null)
            {
                if (Bridge.ArrivingParty == this) { if (retryRemovalAt < 0) retryRemovalAt = 0; }
                else Disband();
                return;
            }
            Testing.FrontierYears.Current?.TurnBack(this);
            MarkReturning();
        }

        internal void MarkReturning()
        {
            phase = PartyPhase.Returning;
            ResumeCrossing();
        }

        /// <summary>Sets a new destination for the leg under way (the path is made again from where the party stands).</summary>
        public void Retarget(WorldObject destination)
        {
            destinationId = destination?.ID ?? -1;
            destinationTile = destination?.Tile ?? PlanetTile.Invalid;
            LivingWorldComponent.Instance?.PartyChanged(this);
            needsPath = true;
            nextTile = PlanetTile.Invalid;
        }

        /// <summary>Sets a bare tile as the destination of the leg under way (a camp moving on); <see cref="Retarget"/> with null would be a lost destination.</summary>
        internal void RetargetTile(PlanetTile tile)
        {
            destinationId = -1;
            destinationTile = tile;
            LivingWorldComponent.Instance?.PartyChanged(this);
            needsPath = true;
            nextTile = PlanetTile.Invalid;
        }

        /// <summary>The tile lies on the rest of the path under way (not the tile the party stands on); false while the path is unknown.</summary>
        internal bool PathAheadHas(PlanetTile tile)
        {
            if (path == null || needsPath) return false;
            for (int i = pathIndex; i < path.Count; i++)
                if (path[i] == tile) return true;
            return false;
        }

        /// <summary>The way home is gone: the party is removed, and its kind may say what that cost.</summary>
        private void GiveUpGoingHome()
        {
            try { kind.Worker.ReturnFailed(this); }
            finally { if (retryRemovalAt < 0) retryRemovalAt = 0; }
            RetryArrivalRemoval();
        }

        /// <summary>Removes the party without arriving anywhere (home gone, nowhere to go).</summary>
        public void Disband()
        {
            if (Destroyed || BlocksPreparation) return;
            try
            {
                if (Unpaid && !TrySettleBalance(out _)) return;
                Destroy();
            }
            catch (CustodyException failure) { DeferArrivalRemoval(failure); }
        }

        internal void RecoverPassengers(Map map)
        {
            if (Destroyed || BlocksPreparation) return;
            PassengerTransfer previous = arrivingPassengers;
            if (pendingRemoval == null) arrivingPassengers ??= new PassengerTransfer(registeredWorld ?? Find.World, stock);
            try
            {
                if (Unpaid && !TrySettleBalance(out _)) return;
                if (ValidHome(registeredWorld, map))
                {
                    if (pendingRemoval == null) Disembark(map);
                    else if (CarryingBody && !transferring)
                    {
                        transferring = true;
                        try { Disembark(pendingRemoval, map); }
                        finally { transferring = false; }
                    }
                }
                Disband();
            }
            catch (CustodyException failure) { DeferArrivalRemoval(failure); }
            finally { arrivingPassengers = previous; }
        }

        internal bool TryPlaceSilver(Map map, out Thing delivered)
        {
            delivered = null;
            int remaining = Mathf.RoundToInt(silver);
            World world = registeredWorld ?? Find.World;
            if (remaining <= 0 || !ValidHome(world, map)) return false;
            IntVec3 drop = DropCellFinder.TradeDropSpot(map);
            while (remaining > 0)
            {
                if (!ValidHome(world, map)) return false;
                // Place at most one stack so the input tracks both merges and the spawned remainder.
                Thing coins = ThingMaker.MakeThing(ThingDefOf.Silver);
                int offered = coins.stackCount = Math.Min(remaining, coins.def.stackLimit);
                bool placed;
                int committed;
                try { placed = GenPlace.TryPlaceThing(coins, drop, map, ThingPlaceMode.Near, out delivered, extraValidator: c => Commissions.PayCell(c, map)); }
                finally
                {
                    // The map saves its lister, which is populated before the cell grid.
                    bool saved = coins.Spawned && coins.Map == map && LiveMap(world, map)
                        && map.listerThings?.Contains(coins) == true;
                    committed = offered - (saved ? 0 : coins.stackCount);
                    remaining -= committed;
                    if (committed > 0) silver = remaining;
                }
                if (!placed || committed == 0) return false;
            }
            return true;
        }

        /// <summary>Test seam: one tick of this party. A fresh tick gives it a fresh path budget (the game is paused in the fixtures, so the tick number never moves).</summary>
        internal void StepForTest(bool freshPathBudget = true)
        {
            if (freshPathBudget)
            {
                pathRequestsThisTick = 0;
                pathSearchTicksThisTick = 0;
                pathDeferredThisTick = 0;
            }
            TickInterval(1);
        }

        internal bool NeedsPathForTest => needsPath;

        protected override void TickInterval(int delta)
        {
            base.TickInterval(delta);
            if (!Spawned || Destroyed || encounterPending || BlocksPreparation || LivingWorldComponent.Instance?.CanAllocate != true) return;
            if (Find.TickManager.TicksGame < tickRetryAt) return;
            try
            {
                TickBody(delta);
                tickFails = 0;
            }
            catch (Exception e) when (e is not CustodyException)
            {
                // Out of here the game would skip every world object and world component after this one, on every tick. The group itself is
                // left as it stands and only waits: sending it home or removing it here would skip its worker's own clean-up.
                tickRetryAt = Find.TickManager.TicksGame + (++tickFails < 3 ? GenDate.TicksPerHour : GenDate.TicksPerDay);
                ResumeCrossing(); // a half made path must not read as "arrived"
                LWLog.ErrorOnce($"a group ({kind?.defName}, {phase}) failed; the world goes on and it tries again later: {e}", Gen.HashCombineInt(0x4c570e04, ID));
            }
        }

        /// <summary>Tests: the next try is due at once.</summary>
        internal void RetryNowForTest() => tickRetryAt = -1;

        private void TickBody(int delta)
        {
            if (retryRemovalAt >= 0)
            {
                RetryArrivalRemoval();
                return;
            }
            if (kind?.UsableWorker != true)
            {
                // Nobody can walk them there any more: they are home the instant way (Homeward.Notify_PartyRemoved), not held on the road for ever.
                if (Walker)
                {
                    Disband();
                    return;
                }
                // Keep the party and its cargo until its worker is repaired. A paid request can still go home to the queue.
                if (phase == PartyPhase.Outbound && deferredParms?.forced == true && CarriesTraderIncident)
                {
                    RequestedTraders.HandBack(this, deferredParms);
                    if (deferredParms == null)
                    {
                        ArrivalHolds.Release(this);
                        TurnBack();
                    }
                }
                return;
            }
            if (!Mourners.BeforeMove(this)) return;
            if (courier != null && !Couriers.BeforeMove(this)) return;
            if (siegeUntilTick >= 0)
            {
                Sieges.Step(this, Find.TickManager.TicksGame);
                return;
            }
            if (campUntilTick >= 0)
            {
                Camps.Step(this, Find.TickManager.TicksGame);
                return;
            }
            if (Holding)
            {
                Arrive();
                return;
            }
            if (needsPath && !TryRecomputePath()) return;
            if (!nextTile.Valid)
            {
                Arrive();
                return;
            }
            // Merchants stop for a while when a player caravan shares their tile, so it can trade with them.
            if (courier == null && kind == LWPartyDefOf.LW_Merchants)
            {
                if (PlayerCaravanHere() == null) waitedTicks = 0; // the next caravan they meet gets a stop too
                else if (waitedTicks < MaxWaitTicks)
                {
                    waitedTicks += delta;
                    return;
                }
            }
            costLeft -= delta * speedFactor;
            while (costLeft <= 0f && !Destroyed)
            {
                Tile = nextTile;
                pathIndex++;
                Camps.NoteStep(this);
                if (Interception.TryEncounter(this)) return;
                if (Camps.TryAmbush(this)) return;
                // The goal may have moved (gravship, captured) or vanished.
                PlanetTile goal = GoalTile;
                if (!goal.Valid)
                {
                    if (phase == PartyPhase.Outbound) kind.Worker.DestinationLost(this);
                    else GiveUpGoingHome();
                    return;
                }
                if (path == null || pathIndex >= path.Count || path[path.Count - 1] != goal)
                {
                    nextTile = PlanetTile.Invalid;
                    if (Tile == goal) Arrive();
                    else needsPath = true;
                    return;
                }
                prevTile = Tile;
                nextTile = path[pathIndex];
                costTotal = CostTo(Tile, nextTile);
                costLeft += costTotal;
            }
        }

        private Caravan PlayerCaravanHere()
        {
            foreach (Caravan c in Find.WorldObjects.Caravans)
                if (c.IsPlayerControlled && c.Tile == Tile) return c;
            return null;
        }

        // ---- ITrader (merchant parties met by player caravans) ----

        public TraderKindDef TraderKind
        {
            get
            {
                if (courier == null && traderKind == null && Faction?.def.caravanTraderKinds is { Count: > 0 } kinds)
                    traderKind = kinds[Mathf.Abs(ID) % kinds.Count];
                return traderKind;
            }
        }

        /// <summary>The kind of trader the party is (a requested caravan is the kind asked for, not the one its id would pick).</summary>
        internal void SetTraderKind(TraderKindDef kind) => traderKind = kind;

        public IEnumerable<Thing> Goods
        {
            get
            {
                if (!AvailableMerchant) return Enumerable.Empty<Thing>();
                EnsureStock();
                return AvailableMerchant ? stock : Enumerable.Empty<Thing>();
            }
        }

        public int RandomPriceFactorSeed => ID * 3571;
        public string TraderName => Label;
        internal bool AvailableMerchant => courier == null && kind != null && kind == LWPartyDefOf.LW_Merchants && !HasPassengerStock
            && !BlocksPreparation && registeredWorld == Find.World && LiveWorldObject(registeredWorld, this) && All.Contains(this);
        public bool CanTradeNow => AvailableMerchant && Faction != null && !Faction.HostileTo(Faction.OfPlayer) && TraderKind != null;
        public float TradePriceImprovementOffsetForPlayer => 0f;
        public TradeCurrency TradeCurrency => TradeCurrency.Silver;

        private void EnsureStock()
        {
            if (courier != null || stock != null) return;
            stock = new ThingOwner<Thing>(this);
            if (TraderKind == null) return;
            var parms = new ThingSetMakerParams { traderDef = TraderKind, tile = Tile, makingFaction = Faction };
            foreach (Thing t in ThingSetMakerDefOf.TraderStock.root.Generate(parms))
            {
                if (t is Pawn pawn) Find.WorldPawns.PassToWorld(pawn, Interception.Unused(pawn)); // no slaves or animals on the road
                else stock.TryAdd(t);
            }
            CompSettlementLife home = OwnedOrigin?.GetComponent<CompSettlementLife>();
            if (home != null && home.Active) MarketTrade.BiasStock(stock, home);
        }

        /// <summary>Test-only: sees the pack animals of a group just before they are loaded.</summary>
        internal static System.Action<List<Pawn>> TestPacks;

        /// <summary>The wares a player caravan saw on the road are the ones at the gate: they replace those the game made for the group's pack animals, so what was
        /// bought is gone, what was sold is there and a spent purse stays spent. False when nobody looked at them on the way (the game's wares stay).</summary>
        internal bool HandOverStock(Lord lord)
        {
            if (courier != null || stock == null) return false;
            List<Pawn> carriers = lord.ownedPawns.Where(p => p.GetTraderCaravanRole() == TraderCaravanRole.Carrier).ToList();
            if (carriers.Count == 0) return false;
            TestPacks?.Invoke(carriers);
            foreach (Pawn p in carriers) p.inventory.innerContainer.ClearAndDestroyContents();
            // Each ware goes to the next animal in turn, and what that one has no room for to another. Only the animals' packs are for sale, so nothing goes to the people:
            // what no animal takes is back in the town's books, before the party and its stock are gone.
            CompSettlementLife home = OwnedOrigin?.GetComponent<CompSettlementLife>();
            int next = 0;
            foreach (Thing t in stock.Where(t => t is not (Pawn or Corpse)).ToList())
            {
                for (int i = 0; i < carriers.Count && stock.Contains(t); i++) stock.TryTransferToContainer(t, carriers[next++ % carriers.Count].inventory.innerContainer);
                if (!stock.Contains(t)) continue;
                LWLog.Message($"no pack animal of {lord.faction?.Name}'s merchants has room for {t.LabelCap}; it goes back to {home?.parent.Label ?? "nobody"}");
                if (home is { initialized: true })
                {
                    if (t.def == ThingDefOf.Silver) LivingWorldComponent.Instance.StateFor(Faction).treasury += t.stackCount;
                    else if (Commodities.Of(t.def) is { silverPerUnit: > 0f } c) home.TradeStock(c, t.MarketValue * t.stackCount / c.silverPerUnit);
                }
                t.Destroy();
            }
            return true;
        }

        public IEnumerable<Thing> ColonyThingsWillingToBuy(Pawn playerNegotiator)
        {
            if (!AvailableMerchant) yield break;
            Caravan caravan = playerNegotiator.GetCaravan();
            if (caravan == null) yield break;
            foreach (Thing t in CaravanInventoryUtility.AllInventoryItems(caravan)) yield return t;
            foreach (Pawn p in caravan.PawnsListForReading)
                if (!caravan.IsOwner(p)) yield return p;
        }

        public void GiveSoldThingToTrader(Thing toGive, int countToGive, Pawn playerNegotiator)
        {
            if (!AvailableMerchant) return;
            EnsureStock();
            Caravan caravan = playerNegotiator.GetCaravan();
            Thing thing = toGive.SplitOff(countToGive);
            thing.PreTraded(TradeAction.PlayerSells, playerNegotiator, this);
            if (thing is Pawn pawn)
            {
                if (caravan != null) CaravanInventoryUtility.MoveAllInventoryToSomeoneElse(pawn, caravan.PawnsListForReading);
                caravan?.RemovePawn(pawn);
                // Sold people live on as world pawns (relations intact), like vanilla settlement trade; animals go home with the herd.
                if (pawn.RaceProps.Humanlike)
                {
                    if (!Find.WorldPawns.Contains(pawn)) Find.WorldPawns.PassToWorld(pawn);
                }
                else if (!pawn.Destroyed) pawn.Destroy();
                return;
            }
            if (!stock.TryAdd(thing, canMergeWithExistingStacks: false)) thing.Destroy();
        }

        public void GiveSoldThingToPlayer(Thing toGive, int countToGive, Pawn playerNegotiator)
        {
            if (!AvailableMerchant) return;
            Caravan caravan = playerNegotiator.GetCaravan();
            Thing thing = toGive.SplitOff(countToGive);
            thing.PreTraded(TradeAction.PlayerBuys, playerNegotiator, this);
            Pawn carrier = caravan == null ? null : CaravanInventoryUtility.FindPawnToMoveInventoryTo(thing, caravan.PawnsListForReading, null);
            if (carrier == null || !carrier.inventory.innerContainer.TryAdd(thing))
            {
                Log.Error($"[LivingWorld] could not give bought {thing.def?.defName} ({thing.thingIDNumber}) to a caravan pawn");
                thing.Destroy();
            }
        }

        public ThingOwner GetDirectlyHeldThings() => stock;

        public void GetChildHolders(List<IThingHolder> outChildren)
        {
            ThingOwnerUtility.AppendThingHoldersFromThings(outChildren, GetDirectlyHeldThings());
            if (courier != null) outChildren.Add(courier);
        }

        public override IEnumerable<Gizmo> GetCaravanGizmos(Caravan caravan)
        {
            foreach (Gizmo g in base.GetCaravanGizmos(caravan)) yield return g;
            if (!caravan.IsPlayerControlled || caravan.Tile != Tile || !CanTradeNow) yield break;
            Pawn negotiator = BestCaravanPawnUtility.FindBestNegotiator(caravan, Faction, TraderKind);
            var cmd = new Command_Action
            {
                defaultLabel = "LW_TradeWithParty".Translate(Label),
                defaultDesc = "LW_TradeWithPartyDesc".Translate(),
                icon = ContentFinder<Texture2D>.Get("UI/Commands/Trade"),
                action = () =>
                {
                    if (negotiator != null && CanTradeNow) Find.WindowStack.Add(new Dialog_Trade(negotiator, this));
                },
            };
            if (negotiator == null) cmd.Disable("CommandTradeFailNoNegotiator".Translate());
            yield return cmd;
        }

        private float CostTo(PlanetTile from, PlanetTile to) => Caravan_PathFollower.CostToMove(kind.ticksPerTile, from, to);

        private static int admissionsTick = -1, admissions;

        private static bool TrySpendPathRequest(int now)
        {
            if (admissionsTick != now) { admissionsTick = now; admissions = 0; }
            if (pathRequestsTick != now)
            {
                pathRequestsTick = now;
                pathRequestsThisTick = 0;
                pathSearchTicksThisTick = 0;
                pathDeferredThisTick = 0;
            }
            // At most MaxPathRequestsPerTick searches, and none after the tick has spent its time budget (the first one is always served: nobody starves).
            bool overCount = pathRequestsThisTick >= MaxPathRequestsPerTick;
            bool overTime = pathRequestsThisTick > 0 && PathMsSoFar >= Tuning.T.pathBudgetMs && (!Testing.AutoTest.Active || pathBudgetForcedTick == now);
            if (overCount || overTime)
            {
                if (overTime && !overCount) StatPathBudgetStops++;
                if (++pathDeferredThisTick > StatPathQueuePeak) StatPathQueuePeak = pathDeferredThisTick;
                return false;
            }
            pathRequestsThisTick++;
            admissions++;
            return true;
        }

        private static WorldPath FindTimedPath(PlanetTile from, PlanetTile to)
        {
            long start = Stopwatch.GetTimestamp();
            try { return from.Layer.Pather.FindPath(from, to, null); }
            finally
            {
                pathSearchTicksThisTick += Stopwatch.GetTimestamp() - start;
                if (PathMsSoFar > StatPathMsPeak) StatPathMsPeak = PathMsSoFar;
            }
        }

        internal static bool TryQuoteLeg(PlanetTile from, PlanetTile to, int pace, out int edges, out int ticks, out bool deferred)
        {
            edges = ticks = 0;
            deferred = false;
            if (!from.Valid || !to.Valid || from == to || from.Layer != to.Layer || pace <= 0) return false;
            int now = Find.TickManager.TicksGame;
            // A forced march can reset the movement quota, never the number of admissions seen by offers.
            if (admissionsTick == now && admissions >= MaxPathRequestsPerTick || !TrySpendPathRequest(now))
            {
                deferred = true;
                return false;
            }
            WorldPath leg = FindTimedPath(from, to);
            try
            {
                if (leg?.Found != true || leg.NodeCount < 2 || leg.FirstNode != from || leg.LastNode != to) return false;
                var nodes = leg.NodesReversed;
                edges = nodes.Count - 1;
                for (int i = edges; i > 0; i--)
                {
                    if (!Find.WorldGrid.IsNeighbor(nodes[i], nodes[i - 1])) return false;
                    int cost = Caravan_PathFollower.CostToMove(pace, nodes[i], nodes[i - 1]);
                    if (cost <= 0 || ticks > int.MaxValue - cost) return false;
                    ticks += cost;
                }
                return ticks > 0;
            }
            finally { leg?.ReleaseToPool(); }
        }

        private bool TryRecomputePath()
        {
            if (!TrySpendPathRequest(Find.TickManager.TicksGame)) return false;
            needsPath = false;
            PlanetTile goal = GoalTile;
            if (!goal.Valid)
            {
                if (phase == PartyPhase.Outbound) kind.Worker.DestinationLost(this);
                else GiveUpGoingHome();
                return false;
            }
            path ??= new List<PlanetTile>();
            path.Clear();
            pathIndex = 0;
            if (Tile == goal)
            {
                nextTile = PlanetTile.Invalid;
                return true;
            }
            PlanetTile keepNext = nextTile;
            WorldPath wp = FindTimedPath(Tile, goal);
            try
            {
                if (wp == null || !wp.Found)
                {
                    if (phase == PartyPhase.Outbound) kind.Worker.DestinationLost(this);
                    else GiveUpGoingHome();
                    return false;
                }
                // NodesReversed: [0] = destination … [last] = start.
                List<PlanetTile> nodes = wp.NodesReversed;
                for (int i = nodes.Count - 2; i >= 0; i--) path.Add(nodes[i]);
            }
            finally
            {
                wp?.ReleaseToPool();
            }
            if (path.Count == 0)
            {
                nextTile = PlanetTile.Invalid;
                return true;
            }
            nextTile = path[0];
            float cost = CostTo(Tile, nextTile);
            // Resuming after a load toward the same tile: keep the progress made.
            if (keepNext == nextTile && costLeft > 0f && costLeft <= cost) costTotal = cost;
            else costTotal = costLeft = cost;
            prevTile = Tile;
            return true;
        }

        internal void SnapshotArrival()
        {
            if (Bridge.ArrivingParty == this && HasPassengerStock)
                arrivingPassengers ??= new PassengerTransfer(registeredWorld ?? Find.World, stock);
        }

        private void Arrive()
        {
            if (BlocksPreparation || encounterPending) return;
            if (retryRemovalAt >= 0) { RetryArrivalRemoval(); return; }
            if (Bridge.IsDispatchingParty(this) || Bridge.IsExecutingVisit(this)) return;
            WorldParty previous = Bridge.ArrivingParty;
            Bridge.ArrivingParty = this;
            try
            {
                if (phase == PartyPhase.Returning)
                {
                    // A returning party waits outside. Its cargo and people still belong to it.
                    if ((kind == LWPartyDefOf.LW_Merchants || kind == LWPartyDefOf.LW_Visitors || kind == LWPartyDefOf.LW_HeirRiders
                        || kind?.workerClass == typeof(PartyWorker_WarBand) || Mourners.Is(this))
                        && Sickness.Shut(ReturnTown?.GetComponent<CompSettlementLife>())) return;
                    SnapshotArrival();
                    if (Unpaid && !TrySettleBalance(out _)) return;
                    try { kind.Worker.ArrivedHome(this); }
                    catch (Exception e) when (e is not CustodyException)
                    {
                        // The worker may have paid already: the group is home, and must not be paid again an hour later.
                        if (retryRemovalAt < 0) retryRemovalAt = 0;
                        throw;
                    }
                    if (retryRemovalAt < 0) retryRemovalAt = 0;
                }
                else
                {
                    // Door workers can wait for days. They snapshot at handover, or removal takes its own manifest.
                    if (!Survivors.Is(this) && !Wards.Is(this) && !Homeward.Is(this)) SnapshotArrival();
                    if (kind.Worker.ArrivedAtDestination(this) && retryRemovalAt < 0) retryRemovalAt = 0;
                }
                if (retryRemovalAt >= 0) RetryArrivalRemoval();
            }
            catch (CustodyException failure) { DeferArrivalRemoval(failure); }
            finally
            {
                arrivingPassengers = null;
                Bridge.ReleaseVisitFinish(this);
                Bridge.ArrivingParty = previous;
            }
        }

        private void RetryArrivalRemoval()
        {
            if (Find.TickManager.TicksGame < retryRemovalAt) return;
            // Reload drops the in-memory manifest. A failed off-home handoff must retry at its
            // actual tile, even if a different player settlement is still available for silver.
            if (CarryingBody || Unpaid && HasPassengerStock && pendingRemoval == null) RecoverPassengers(PlayerHome());
            else Disband();
        }

        private void DeferArrivalRemoval(CustodyException failure)
        {
            PassengerTransfer transfer = pendingRemoval;
            World world = transfer?.World ?? registeredWorld ?? Find.World;
            Exception cause = RestoreRegistration(world, failure);
            if (transfer != null)
            {
                // The manifest does not survive a save. Return any loose passenger to the registered source.
                transfer.Failure = cause;
                transferring = true;
                try
                {
                    if (world == Find.World && LiveWorldObject(world, this))
                        foreach (var (member, pawn) in transfer.Manifest)
                            if (pawn != null && !HasCustody(world, pawn)) RecoverPassenger(transfer, member, pawn, allowRegistry: false);

                    if (world != null && world == Find.World)
                        foreach (var (member, pawn) in transfer.Manifest)
                        {
                            if (pawn == null || HasCustody(world, pawn)) continue;
                            if (!LiveWorldObject(world, this) && StockOwns(transfer.Source, member, pawn))
                                Attempt(() => pawn.holdingOwner.Remove(pawn), ref transfer.Failure);
                            PlanetTile at = Tile;
                            bool player = !pawn.Dead && pawn.Faction == Faction.OfPlayer;
                            if (player && CanReceive(world, pawn) && pawn.carryTracker?.CarriedThing is not Pawn
                                && Invitations.TrySurfaceTile(at, out _) && at.LayerDef.canFormCaravans && world.pathGrid.Passable(at))
                                Attempt(() => CaravanMaker.MakeCaravan(new[] { pawn }, Faction.OfPlayer, at, addToWorldPawnsIfNotAlready: true),
                                    ref transfer.Failure);
                            Caravan caravan = player ? pawn.holdingOwner?.Owner as Caravan : null;
                            bool registryRescue = player && caravan == null;
                            bool wasTeleporting = pawn.teleporting;
                            // Vanilla keeps the faction of an in-transit pawn during world registration.
                            if (registryRescue) pawn.teleporting = true;
                            try { PassToRegistry(world, pawn, caravan, ref transfer.Failure); }
                            finally { if (registryRescue) pawn.teleporting = wasTeleporting; }
                            if (InRegistry(world, pawn) && world.worldPawns.ForcefullyKeptPawns.Contains(pawn) && HasCustody(world, pawn))
                                Log.WarningOnce($"[LivingWorld] Arrival retry stored pawn {pawn.thingIDNumber} in world pawns after party {ID} could not keep custody.",
                                    Gen.HashCombineInt(0x4C575243, pawn.thingIDNumber));
                        }
                }
                finally { transferring = false; }
                cause = transfer.Failure;
            }
            ReportCustodyFailure("arrival removal retry", cause);
            if (transfer != null)
                foreach (var (_, pawn) in transfer.Manifest)
                    if (pawn != null && !HasCustody(world, pawn))
                        Log.ErrorOnce($"[LivingWorld] Arrival retry could not save pawn {pawn.thingIDNumber} from party {ID}: {cause}",
                            Gen.HashCombineInt(0x4C575245, pawn.thingIDNumber));
            if (world == Find.World && LiveWorldObject(world, this)) ScheduleRecovery();
        }

        /// <summary>A tile some steps ahead on the current path (or the goal), for tests and previews.</summary>
        public PlanetTile PeekPath(int ahead)
        {
            if (path == null || path.Count == 0) return GoalTile;
            return path[System.Math.Min(path.Count - 1, pathIndex + ahead)];
        }

        /// <summary>Ticks until arrival along the current path (estimate).</summary>
        public int TicksToArrive()
        {
            if (kind == null) return 0;
            if (path == null || needsPath) return EstimateTicksStraight();
            float total = Mathf.Max(0f, costLeft);
            for (int i = pathIndex; i + 1 < path.Count; i++) total += CostTo(path[i], path[i + 1]);
            return Mathf.RoundToInt(total / Mathf.Max(0.01f, speedFactor));
        }

        internal bool HasOutboundPathTo(MapParent parent)
        {
            if (parent == null || phase != PartyPhase.Outbound || needsPath || destinationId != parent.ID
                || !Invitations.TrySurfaceTile(parent.Tile, out PlanetLayer goalLayer)
                || !Invitations.TrySurfaceTile(Tile, out PlanetLayer layer) || goalLayer != layer
                || !Invitations.TrySurfaceTile(destinationTile, out PlanetLayer stored) || stored != layer || destinationTile != parent.Tile) return false;
            if (Tile == parent.Tile) return !nextTile.Valid;
            if (path == null || pathIndex < 0 || pathIndex >= path.Count || !nextTile.Valid) return false;
            for (int i = pathIndex; i < path.Count; i++)
                if (!Invitations.TrySurfaceTile(path[i], out PlanetLayer segment) || segment != layer) return false;
            return path[pathIndex] == nextTile && path[path.Count - 1] == parent.Tile;
        }

        internal int EstimateArrivalForKnownDestination(PlanetTile destination)
        {
            PlanetTile legGoal = phase == PartyPhase.Returning ? GoalTile : destinationTile;
            if (kind == null || !Invitations.TrySurfaceTile(Tile, out PlanetLayer layer)
                || !Invitations.TrySurfaceTile(destination, out PlanetLayer goalLayer) || layer != goalLayer
                || !Invitations.TrySurfaceTile(legGoal, out PlanetLayer stored) || stored != layer || legGoal != destination)
                return -1;
            if (nextTile.Valid && (!Invitations.TrySurfaceTile(nextTile, out PlanetLayer next) || next != layer)) return -1;
            float speed = Mathf.Max(0.01f, speedFactor);
            if (path == null || needsPath)
                return Mathf.RoundToInt(Find.WorldGrid.ApproxDistanceInTiles(Tile, destination) * kind.ticksPerTile * 1.3f / speed);
            if (Tile == destination && !nextTile.Valid && (path.Count == 0 || pathIndex == path.Count)) return 0;
            if (pathIndex < 0 || pathIndex >= path.Count || !nextTile.Valid) return -1;
            for (int i = pathIndex; i < path.Count; i++)
                if (!Invitations.TrySurfaceTile(path[i], out PlanetLayer here) || here != layer) return -1;
            if (path[pathIndex] != nextTile || path[path.Count - 1] != destination) return -1;
            float total = Mathf.Max(0f, costLeft);
            for (int i = pathIndex; i + 1 < path.Count; i++) total += CostTo(path[i], path[i + 1]);
            return Mathf.RoundToInt(total / speed);
        }

        private int EstimateTicksStraight()
        {
            PlanetTile goal = GoalTile;
            if (!goal.Valid) return 0;
            return Mathf.RoundToInt(Find.WorldGrid.ApproxDistanceInTiles(Tile, goal) * kind.ticksPerTile * 1.3f / Mathf.Max(0.01f, speedFactor));
        }

        /// <summary>Speeds the party up so it arrives within maxTicks (forced march); computes the path if needed.</summary>
        public void LimitTravelTime(int maxTicks)
        {
            if (!CanTravel) return;
            if (needsPath)
            {
                pathRequestsThisTick = 0;
                TryRecomputePath();
            }
            int t = TicksToArrive();
            if (t > maxTicks && maxTicks > 0) speedFactor *= t / (float)maxTicks;
        }

        public override void DrawExtraSelectionOverlays()
        {
            base.DrawExtraSelectionOverlays();
            if (!PublicGoal) return;
            // Lifted off the surface like vanilla caravan paths, or terrain hides the line.
            const float lift = 0.08f;
            if (Besieging)
            {
                if (Destination is { Spawned: true } town)
                {
                    Vector3 a = DrawPos;
                    a += a.normalized * lift;
                    Vector3 b = town.DrawPos;
                    b += b.normalized * lift;
                    GenDraw.DrawWorldLineBetween(a, b);
                }
                return;
            }
            if (path == null || needsPath) return;
            Vector3 from = DrawPos;
            from += from.normalized * lift;
            for (int i = pathIndex; i < path.Count; i++)
            {
                Vector3 to = Find.WorldGrid.GetTileCenter(path[i]) + Tile.Layer.Origin;
                to += to.normalized * lift;
                GenDraw.DrawWorldLineBetween(from, to);
                from = to;
            }
        }

        public override string GetInspectString()
        {
            if (courier != null && courier.stage != TripStage.Homeward) return Couriers.Inspect(this);
            var sb = new StringBuilder(base.GetInspectString());
            void Line(string s)
            {
                if (s.NullOrEmpty()) return;
                if (sb.Length > 0) sb.AppendLine();
                sb.Append(s);
            }
            if (Camps.IsCamp(this) && kind?.UsableWorker == true)
            {
                Line(Camps.InspectLine(this));
                return sb.ToString();
            }
            if (Homeward.Is(this) && kind?.UsableWorker == true)
            {
                Line(kind.Worker.InspectExtra(this));
                return sb.ToString();
            }
            if (Mathf.RoundToInt(strength) > 0) Line("LW_Party_Strength".Translate(deferredParms != null && deferredDef?.defName == MercenariesCompat.RaidName ? MercenariesCompat.Strength(strength) : BandSize.Word(strength)));
            if (kind?.UsableWorker != true) Line("LW_Party_WorkerUnavailable".Translate());
            if (AwaitingPayment) Line("LW_Audit_Held".Translate(ID.Named("PARTY"), silver.Named("SILVER")));
            bool ownLine = Survivors.Is(this) || Wards.Is(this); // said of the group itself, whoever may know its goal
            if (ownLine && kind?.UsableWorker == true) Line(kind.Worker.InspectExtra(this));
            if (!PublicGoal)
            {
                // A hold is visible at our own door even after the march announcement expires on load.
                // Keep the origin, route, travel estimate and worker details behind the disclosure gate.
                if (Holding && retryRemovalAt < 0 && kind?.WorkerReady == true && phase == PartyPhase.Outbound
                    && deferredParms?.target is Map map && ValidHome(Find.World, map) && map.Tile == Tile
                    && map.Parent == Destination && VisibleOnLayer(this) && VisibleOnLayer(map.Parent))
                {
                    Line(ArrivalHolds.InspectLine(this));
                    Line(TraderKinds.Line(this));
                }
                if (Riders.RiderOf(this) is { } rider && Bounties.For(rider) is { phase: BountyPhase.Open } bounty)
                    Line((Riders.MeansToLead(this, rider) ? "LW_Audit_RiderAvenger" : "LW_Audit_Rider").Translate(rider.name, bounty.reward, bounty.posterName ?? "?"));
                Line(Signposts.Trade(this));
                return sb.ToString();
            }
            if (retryRemovalAt >= 0) return sb.ToString();
            WorldObject dest = phase == PartyPhase.Returning ? ReturnTown : Destination;
            string destLabel = dest?.Label ?? (phase == PartyPhase.Returning ? originName : null) ?? "LW_Party_Somewhere".Translate().Resolve();
            string stopLine = NextStop.InspectLine(this);
            if (stopLine != null) Line(stopLine);
            else if (!Besieging) Line((phase == PartyPhase.Returning ? "LW_Party_ReturningTo" : "LW_Party_HeadingTo").Translate(destLabel));
            if (phase == PartyPhase.Outbound && PublicOrigin && originName != null) Line("LW_Party_From".Translate(originName));
            if (PlayerEnvoy && CargoValue > 1f) Line("LW_Party_Cargo".Translate(Mathf.RoundToInt(CargoValue)));
            Line(Besieging ? Sieges.InspectLine(this) : ArrivalHolds.InspectLine(this) ?? "LW_Party_ETA".Translate(TicksToArrive().ToStringTicksToPeriod()).Resolve());
            if (phase == PartyPhase.Outbound) Line(TraderKinds.Line(this));
            if (stopLine == null && (PlayerEnvoy || PublicOrigin))
            {
                if (!ownLine) Line(kind.Worker.InspectExtra(this));
                Line(Riders.InspectLine(this));
            }
            Line(Signposts.Trade(this));
            return sb.ToString();
        }

        public override IEnumerable<Gizmo> GetGizmos()
        {
            foreach (Gizmo g in base.GetGizmos()) yield return g;
            if (Survivors.Is(this) && Survivors.CanChoose(this) && Survivors.ForParty(this) is { factionA: -1 } sent)
                yield return new Command_Action
                {
                    defaultLabel = "LW_Sick_Decide".Translate(), defaultDesc = Survivors.DoorLine(this),
                    icon = LWIcons.BringHome, action = () => Survivors.AskAtDoor(this, sent),
                };
            if (holdState == ArrivalHold.Screening && PlagueTravel.Marked(this))
                yield return new Command_Action
                {
                    defaultLabel = "LW_Sick_Decide".Translate(), defaultDesc = PlagueTravel.Door(this),
                    icon = LWIcons.BringHome, action = () => PlagueTravel.Ask(this),
                };
            if (courier != null)
            {
                if (courier.Local) yield return CourierOffers.CallOff(this);
                yield break;
            }
            if (!CanTravel && !BlocksPreparation && Faction == Faction.OfPlayer && HasPassengerStock)
                yield return new Command_Action
                {
                    defaultLabel = "LW_ReturnPassengers".Translate(),
                    icon = LWIcons.BringHome,
                    action = () =>
                    {
                        if (!Destroyed && Faction == Faction.OfPlayer && !CanTravel && !BlocksPreparation && HasPassengerStock) RecoverPassengers(PlayerHome());
                    },
                };
            if (Prefs.DevMode && CanTravel && Camping)
                yield return new Command_Action
                {
                    defaultLabel = "DEV: Camp +1 day",
                    action = () =>
                    {
                        if (!Destroyed && Camping) campUntilTick -= GenDate.TicksPerDay; // a day of the camp's dwell has passed
                    },
                };
            if (Prefs.DevMode && CanTravel)
                yield return new Command_Action
                {
                    defaultLabel = "DEV: Arrive now",
                    action = () =>
                    {
                        if (Destroyed || !Prefs.DevMode || !CanTravel) return;
                        if (Besieging)
                        {
                            siegeUntilTick = Find.TickManager.TicksGame; // a camped band storms at its next step
                            return;
                        }
                        if (Camping)
                        {
                            campUntilTick = Find.TickManager.TicksGame; // a bandit camp breaks camp at its next step
                            return;
                        }
                        PlanetTile goal = GoalTile;
                        if (goal.Valid) Tile = goal;
                        nextTile = PlanetTile.Invalid;
                        needsPath = false;
                        Arrive();
                    },
                };
        }

        public override void ExposeData()
        {
            base.ExposeData();
            // Keep an unresolved named def across a save so restoring it can resume the original party.
            if (Scribe.mode == LoadSaveMode.Saving && kind == null && unresolvedKindName != null)
                Scribe_Values.Look(ref unresolvedKindName, "kind");
            else
                Scribe_Defs.Look(ref kind, "kind");
            if (Scribe.mode == LoadSaveMode.LoadingVars && kind == null)
                unresolvedKindName = Scribe.loader.curXmlParent["kind"]?.InnerText;
            Scribe_Values.Look(ref phase, "phase");
            Scribe_Values.Look(ref schemaVersion, "schema");
            Scribe_Values.Look(ref originId, "originId", -1);
            Scribe_Values.Look(ref destinationId, "destinationId", -1);
            Scribe_Values.Look(ref destinationTile, "destinationTile", PlanetTile.Invalid);
            Scribe_Values.Look(ref strength, "strength");
            Scribe_Values.Look(ref silver, "silver");
            if (Scribe.mode == LoadSaveMode.LoadingVars && ModRaids.Gone(Scribe.loader.curXmlParent["deferredDef"]?.InnerText)) deferredDef = null;
            else Scribe_Defs.Look(ref deferredDef, "deferredDef");
            Scribe_Deep.Look(ref deferredParms, "deferredParms");
            Scribe_Values.Look(ref contextId, "contextId", -1);
            Scribe_Values.Look(ref strengthPaid, "strengthPaid");
            Scribe_Values.Look(ref speedFactor, "speedFactor", 1f);
            Scribe_Values.Look(ref originName, "originName");
            Scribe_Values.Look(ref departedTicks, "departed", -1);
            Scribe_Values.Look(ref targetFactionId, "targetFaction", -1);
            Scribe_Values.Look(ref pay, "pay");
            Scribe_Values.Look(ref scaleMercenaryHelp, "lw_scaleMercenaryHelp");
            Scribe_Values.Look(ref secondFactionId, "secondFaction", -1);
            Scribe_Values.Look(ref mission, "mission");
            Scribe_Values.Look(ref population, "population");
            Scribe_Values.Look(ref recordId, "recordId", -1);
            if (courier != null || Scribe.mode != LoadSaveMode.Saving) Scribe_Deep.Look(ref courier, "lw_courierLoad", this);
            Scribe_Values.Look(ref siegeUntilTick, "siegeUntil", -1);
            Scribe_Values.Look(ref siegeFactionId, "siegeFaction", -1);
            Scribe_Values.Look(ref siegeDrainTick, "siegeDrain", -1);
            Scribe_Values.Look(ref siegeEngagedTick, "siegeEngaged", -1);
            Scribe_Values.Look(ref holdState, "holdState");
            Scribe_Values.Look(ref greySurvivors, "lw_greySurvivors");
            Scribe_Values.Look(ref sickFrom, "lw_sickFrom", -1);
            Scribe_Values.Look(ref sickShare, "lw_sickShare");
            Scribe_Values.Look(ref holdUntilTick, "holdUntil", -1);
            Scribe_Values.Look(ref holdCheckTick, "holdCheck", -1);
            Scribe_Values.Look(ref holdBlockerId, "holdBlocker", -1);
            Scribe_Values.Look(ref holdBlockerName, "holdBlockerName");
            Scribe_Values.Look(ref lw_abroadSince, "lw_abroadSince", -1);
            Scribe_Values.Look(ref lw_abroadUntil, "lw_abroadUntil", -1);
            Scribe_Defs.Look(ref lw_abroadSkill, "lw_abroadSkill");
            Scribe_Values.Look(ref lw_abroadTown, "lw_abroadTown");
            Scribe_Values.Look(ref lw_abroadBattle, "lw_abroadBattle");
            Scribe_Values.Look(ref lw_calledHome, "lw_calledHome");
            Scribe_Values.Look(ref lw_threatId, "lw_threatId", -1);
            Scribe_Values.Look(ref lw_npcVisit, "lw_npcVisit");
            Scribe_Values.Look(ref lw_stopsLeft, "lw_stopsLeft", 0);
            Scribe_Values.Look(ref lw_figureId, "lw_figure", -1);
            Scribe_Values.Look(ref campUntilTick, "campUntil", -1);
            Scribe_Values.Look(ref campEngagedTick, "campEngaged", -1);
            Scribe_Values.Look(ref campMsgTick, "campMsg", -1);
            Scribe_Values.Look(ref campSeenTick, "campSeen", -1);
            if (Scribe.mode != LoadSaveMode.Saving || Camping && tollPasses != null) Scribe_Collections.Look(ref tollPasses, "tollPasses", LookMode.Value, LookMode.Value);
            if (Scribe.mode != LoadSaveMode.Saving || Camping && tollNotices?.Count > 0) Scribe_Collections.Look(ref tollNotices, "tollNotices", LookMode.Value, LookMode.Value);
            if (Scribe.mode != LoadSaveMode.Saving || Camping && tollPaid?.Count > 0) Scribe_Collections.Look(ref tollPaid, "tollPaid", LookMode.Value);
            Scribe_Values.Look(ref prevTile, "prevTile", PlanetTile.Invalid);
            Scribe_Values.Look(ref nextTile, "nextTile", PlanetTile.Invalid);
            Scribe_Values.Look(ref costLeft, "costLeft");
            Scribe_Values.Look(ref costTotal, "costTotal", 1f);
            CommodityScribe.Look(ref cargo, "cargo");
            Scribe_Values.Look(ref tollSilver, "tollSilver");
            if (mission == Camps.Camp) CommodityScribe.Look(ref tollCargo, "tollCargo");
            Scribe_Deep.Look(ref stock, "stock", this);
            Scribe_Defs.Look(ref traderKind, "traderKind");
            Scribe_Values.Look(ref waitedTicks, "waitedTicks");
            Scribe_Values.Look(ref retryRemovalAt, "retryRemovalAt", -1);
            if (Scribe.mode == LoadSaveMode.PostLoadInit)
            {
                needsPath = true;
                schemaVersion = Schema;
                if (kind == null && unresolvedKindName == null) kind = LWPartyDefOf.LW_Merchants; // old saves with no kind field
            }
        }
    }

    /// <summary>Saves per-commodity arrays by defName, so commodity defs can change without breaking saves.</summary>
    public static class CommodityScribe
    {
        public static void Look(ref float[] values, string label)
        {
            Dictionary<string, float> byName = null;
            if (Scribe.mode == LoadSaveMode.Saving)
            {
                byName = new Dictionary<string, float>();
                if (values != null)
                    foreach (CommodityDef c in Commodities.All)
                        if (c.index < values.Length && values[c.index] != 0f) byName[c.defName] = values[c.index];
            }
            Scribe_Collections.Look(ref byName, label, LookMode.Value, LookMode.Value);
            if (Scribe.mode == LoadSaveMode.LoadingVars)
            {
                values = new float[Commodities.Count];
                if (byName != null)
                    foreach (CommodityDef c in Commodities.All)
                        if (byName.TryGetValue(c.defName, out float v)) values[c.index] = v;
            }
        }
    }

    /// <summary>
    /// A colonist away with a party of the colony (a mercenary contract) keeps the game going, like a colonist lent to a
    /// quest: vanilla only counts maps, caravans and transporters.
    /// </summary>
    [HarmonyPatch(typeof(GameEnder), nameof(GameEnder.CheckOrUpdateGameOver))]
    public static class Patch_GameEnder_CheckOrUpdateGameOver
    {
        public static void Postfix(GameEnder __instance)
        {
            if (__instance == null || !__instance.gameEnding) return;
            foreach (WorldParty p in WorldParty.All)
                if (p.Faction == Faction.OfPlayer && p.Passengers.Any(c => !c.Dead && c.IsFreeColonist))
                {
                    __instance.gameEnding = false;
                    return;
                }
        }
    }
}
