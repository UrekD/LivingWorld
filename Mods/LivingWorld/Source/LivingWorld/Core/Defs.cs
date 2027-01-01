using System.Collections.Generic;
using RimWorld;
using UnityEngine;
using Verse;

namespace LivingWorld
{
    /// <summary>A traded good class in the world economy (food, weapons, …). Stock and prices are tracked per settlement.</summary>
    public class CommodityDef : Def
    {
        /// <summary>Things in these categories (recursively) count as this commodity in trade.</summary>
        public List<ThingCategoryDef> thingCategories = new List<ThingCategoryDef>();
        public List<ThingDef> thingDefs = new List<ThingDef>();
        /// <summary>Daily output per inhabitant before modifiers, in silver of value.</summary>
        public float productionPerCapita;
        /// <summary>Daily use per inhabitant, in silver of value.</summary>
        public float consumptionPerCapita;
        /// <summary>Production multiplier by faction tech level (x = (int)TechLevel).</summary>
        public SimpleCurve productionByTech;
        public SimpleCurve consumptionByTech;
        // Tile drivers (each 0..1) add weight × driver to the production multiplier.
        public float fertilityWeight;
        public float wildlifeWeight;
        public float hillsWeight;
        public float coastWeight;
        public float riverWeight;
        /// <summary>Land-bound goods: output per head falls as the settlement fills its land (pop / capacity).</summary>
        public float crowdingSensitivity;
        /// <summary>How much output follows the growing season (0: the same all year). The yearly total is unchanged.</summary>
        public float seasonality;
        /// <summary>Concrete goods a merchant may commission from the colony when their town is short of this (People/Commissions).</summary>
        public List<CommissionGood> commissionGoods = new List<CommissionGood>();
        /// <summary>Days of consumption a settlement wants in stock; stock beyond maxStockDays spoils or is used up.</summary>
        public float targetStockDays = 10f;
        public float maxStockDays = 40f;
        /// <summary>Price factor = clamp((target / stock) ^ elasticity).</summary>
        public float elasticity = 0.5f;
        /// <summary>Consumption multiplier while the owning faction is at war.</summary>
        public float warDemandFactor = 1f;
        /// <summary>Running out means hunger: population and prosperity fall.</summary>
        public bool essential;
        public string specialtyLabel;
        public Color color = Color.white;
        /// <summary>Silver worth of one unit (one unit of food feeds a person for a day); converts player trade.</summary>
        public float silverPerUnit = 20f;

        public float ProductionTechFactor(TechLevel tech) => productionByTech?.Evaluate((int)tech) ?? 1f;
        public float ConsumptionTechFactor(TechLevel tech) => consumptionByTech?.Evaluate((int)tech) ?? 1f;
    }

    /// <summary>A thing and how many make one commission.</summary>
    public class CommissionGood
    {
        public ThingDef thing;
        public int count = 1;
    }

    /// <summary>Multipliers on what a faction tends to do, shared by faction traits and ruler traits.</summary>
    public abstract class TemperamentDef : Def
    {
        public float commonality = 1f;
        public float warPropensity = 1f;
        public float tradeVolume = 1f;
        public float expansion = 1f;
        public float treatyKeeping = 1f;
        public float militarization = 1f;
        public float playerTolerance = 1f;
        public float growth = 1f;
    }

    /// <summary>A temperament a faction can have; multipliers on what the faction tends to do.</summary>
    public class FactionTraitDef : TemperamentDef
    {
        public TechLevel minTech = TechLevel.Undefined;
        public TechLevel maxTech = TechLevel.Archotech;
        /// <summary>Only for (or never for) permanent enemies such as pirates.</summary>
        public bool? permanentEnemy;
        public List<FactionTraitDef> conflictsWith = new List<FactionTraitDef>();

        public bool CanApplyTo(Faction f)
        {
            TechLevel t = f.def.techLevel;
            if (t < minTech || t > maxTech) return false;
            if (permanentEnemy.HasValue && permanentEnemy.Value != f.def.permanentEnemy) return false;
            return true;
        }
    }

    /// <summary>The temperament of a faction's current ruler (two per ruler, drawn at accession), and what it makes them want.</summary>
    public class RulerTraitDef : TemperamentDef
    {
        public List<RulerTraitDef> conflictsWith = new List<RulerTraitDef>();
        /// <summary>Weights for the ruler's goal at accession (multiplied over both traits).</summary>
        public float conquerWeight = 1f;
        public float avengeWeight = 1f;
        public float prosperWeight = 1f;
        public float expandWeight = 1f;
    }

    /// <summary>Size class of a settlement (hamlet … city), chosen by population.</summary>
    public class SettlementTierDef : Def
    {
        public int minPopulation;
        public int order;
        /// <summary>Garrison strength points per inhabitant at militarization 1.</summary>
        public float garrisonPerCapita = 2f;
        /// <summary>Multiplier on trader stock size and caravan capacity.</summary>
        public float tradeFactor = 1f;
        /// <summary>Defense multiplier in battles (walls, towers).</summary>
        public float fortification = 1f;
        // Town maps (Settlements/TownMaps.cs); the defaults leave vanilla's generation as it is.
        /// <summary>Scales the width and height of the town's rect on its map (never below 20 cells).</summary>
        public float townMapRectScale = 1f;
        /// <summary>Scales the defenders' raid points of the tier's normal force.</summary>
        public float townMapPointsFactor = 1f;
        /// <summary>Scales the loot's market value.</summary>
        public float townMapLootFactor = 1f;
        /// <summary>Width of the edge defences (0 = open); -1 leaves vanilla's choice.</summary>
        public int townMapEdgeDefense = -1;
    }

    public enum ChronicleImportance : byte { Minor, Notable, Major }

    public enum ChronicleCategory : byte { Settlement, Economy, Diplomacy, War, People, Player, Disaster }

    /// <summary>A kind of world event recorded in the chronicle. <c>text</c> takes named arguments in braces.</summary>
    public class ChronicleEventDef : Def
    {
        [MustTranslate] public string text;
        public ChronicleImportance importance = ChronicleImportance.Minor;
        public ChronicleCategory category;
        /// <summary>Letter used when the event is sent individually (involves the player, or letter policy "all").</summary>
        public LetterDef letterDef;
        /// <summary>Events that involve the player get their own letter (otherwise they only go to the digest).</summary>
        public bool letterWhenPlayerInvolved = true;
        /// <summary>Counts for the colony's renown when it involves the player. Off for what others did to the colony.</summary>
        public bool renown = true;
    }

    /// <summary>All numeric tuning of the simulation, in one def (LW_Tuning) so balance needs no recompile.</summary>
    public class LivingWorldTuningDef : Def
    {
        // Biotech pollution: no effect below the floor; full-strength food and plague factors, and the chronicle threshold.
        public float pollutionFloor = 0.05f;
        public float pollutionFoodFactor = 0.5f;
        public float pollutionPlagueFactor = 4f;
        public float pollutionChronicle = 0.2f;
        // Population
        public FloatRange initialPopulationByTier = new FloatRange(20f, 400f);
        public float baseGrowthPerDay = 0.004f;
        public float famineDeclinePerDay = 0.06f;
        public int minPopulation = 8;
        public int maxPopulation = 1500;
        // Prosperity
        public float prosperityDriftPerDay = 0.03f;
        // Garrison
        public float garrisonRegenPerDay = 0.05f;
        public float garrisonUpkeepPerPoint = 0.02f;
        // Treasury
        public float taxPerCapitaPerDay = 0.15f;
        public float tradeTaxRate = 0.1f;
        public float courtSpendRate = 0.02f;
        public float courtSpendFree = 5000f;
        // Markets
        public float minPriceFactor = 0.5f;
        public float maxPriceFactor = 2.5f;
        // Chronicle
        public int maxMinorEntries = 1500;
        public int digestMaxLines = 6;
        // News (Story/NewsRelevance.cs, Follows.cs): what reaches the player first, what the player follows, and how much of the chronicle is kept
        /// <summary>Notable and Major entries kept at most (the oldest unprotected quarter goes when it is passed; minor ones have maxMinorEntries).</summary>
        public int maxMajorEntries = 3000;
        /// <summary>Entries younger than this many game days, and the ones not yet delivered, are never pruned (the systems that look back over the chronicle: feuds 60 days, visitors 15).</summary>
        public int newsProtectDays = 60;
        /// <summary>Relevance of an entry: weight of a Major one (a Notable weighs 1, a Minor 0.5), and the factor when it touches the colony or something followed. Keep newsMajorWeight × newsFarFloor × newsTouchFactor below 1: a far Major never outranks a near Notable.</summary>
        public float newsMajorWeight = 2f;
        public float newsTouchFactor = 2f;
        /// <summary>Tiles around the colony that count as near (stretched to its nearest few towns like the other neighbourhood ranges), the share of relevance left at three times that range and beyond, and the share for an entry with no place at all.</summary>
        public float newsNearRange = 20f;
        public float newsFarFloor = 0.15f;
        public float newsUnknownProximity = 0.4f;
        /// <summary>Things the player can follow at once, and the letters followed news may send in a game day (the rest goes to the digest).</summary>
        public int followMax = 24;
        public int followLettersPerDay = 3;
        /// <summary>The Region page's "near you" list: how far back it looks (game days) and how many rows it shows.</summary>
        public int regionNearDays = 30;
        public int regionMaxRows = 15;
        /// <summary>The Region page's open matters: at most this many rows (then one "n more" line).</summary>
        public int regionMattersMax = 20;
        // Roads (Systems/Roads.cs)
        /// <summary>Decayed goods delivered between two towns that make them want a road (calibrate: ~10–30 routes in a 10-year world).</summary>
        public float roadTrafficThreshold = 500f;
        public float roadTrafficDecayPerDay = 0.98f;
        public int roadCheckDays = 10;
        /// <summary>Path searches per check, world-wide.</summary>
        public int roadPlanAttempts = 3;
        public int roadNpcMaxEdges = 24;
        public int roadPlayerMaxEdges = 30;
        public int roadPlanBackoffDays = 60;
        public int roadAbandonBackoffDays = 120;
        public int roadOpenPerFaction = 2;
        public int roadOpenWorldwide = 20;
        public int roadBlockedDaysToAbandon = 30;
        public int roadDegradeDays = 30;
        /// <summary>Most often NPC road changes redraw the roads layer (a whole-planet rebuild) while the world view is drawn, in days; a player's link redraws at once.</summary>
        public int roadRedrawMinDays = 3;
        public float roadDegradeStep = 0.25f;
        /// <summary>Silver per laid link: dirt, stone; times the terrain factor (1 + step per hilliness level above flat).</summary>
        public float roadCostDirt = 20f;
        public float roadCostStone = 50f;
        public float roadTerrainStep = 0.25f;
        /// <summary>Silver an NPC faction keeps back: its routes are built only from the surplus above this, so roads never compete with founding (<c>Expansion</c> needs 600) or the military.</summary>
        public float roadTreasuryReserve = 800f;
        /// <summary>The player's caravan: work per link (at construction speed 1, in ticks), stone blocks per stone link, total XP per link.</summary>
        public float roadWorkPerEdge = 45000f;
        public int roadStoneBlocksPerEdge = 25;
        public float roadXpPerEdge = 1000f;
        /// <summary>Road links followed from a colony when deciding which towns it is joined to.</summary>
        public int roadConnectEdges = 60;
        public float roadNeighbourFactor = 1.5f;
        /// <summary>Fame a joined, friendly town gains every <see cref="roadFameDays"/>, up to the ceiling (never lowers fame above it).</summary>
        public float roadFameGain = 0.01f;
        public float roadFameCeiling = 0.5f;
        public int roadFameDays = 10;
        // Road contracts (Systems/RoadContracts.cs)
        /// <summary>Base range (tiles) for both towns from the colony; <c>Neighbourhood.Radius</c> stretches it to the 4th-nearest town (the stretch capped at 40).</summary>
        public float roadContractRange = 30f;
        /// <summary>Least days between two offers, and the days an offer stays open (also its letter's timeout).</summary>
        public int roadContractIntervalDays = 30;
        public int roadContractDays = 60;
        /// <summary>Path searches one offer search may make.</summary>
        public int roadContractPlanAttempts = 2;
        /// <summary>The price: this times what the NPC builder would spend on the links with no road yet, at least the minimum.</summary>
        public float roadContractPayFactor = 1f;
        public int roadContractMinPay = 100;
        /// <summary>Silver the payer must keep after paying, at offer time (the NPC builder's own reserve, kept separate so tests can lower it).</summary>
        public float roadContractReserve = 800f;
        /// <summary>A declined, lapsed or unplannable pair is not offered again for this long; a planned pair whose payer cannot afford the price, for the second number.</summary>
        public int roadContractSkipDays = 120;
        public int roadContractPoorSkipDays = 30;
        /// <summary>What a completed contract gives: fame each town gains, goodwill each town's faction gains (once per faction).</summary>
        public float roadContractFame = 0.1f;
        public int roadContractGoodwill = 6;
        // Town maps (Settlements/CompSettlementLife.cs: scars)
        /// <summary>A lost attack shows in full this many days, then fades linearly to nothing at <see cref="townScarFadeDays"/>.</summary>
        public int townScarFullDays = 10;
        public int townScarFadeDays = 60;
        // World overlay (UI/WorldOverlay.cs)
        /// <summary>The prosperity heatmap changes a town's colour band only when its prosperity is this far past the band's edge (no flicker at an edge); the shortage heatmap the same for the price factor.</summary>
        public float overlayHeatHysteresis = 0.02f;
        public float overlayPriceHysteresis = 0.05f;
        /// <summary>The war fronts overlay marks battles (the chronicle's attacks on towns) of this many days back, fading with age.</summary>
        public int overlayBattleDays = 30;
        /// <summary>A line on the world map (a war band to its target) is drawn as great-circle segments of about this many tiles, so it follows the globe.</summary>
        public float overlayLineSegmentTiles = 3f;
        /// <summary>At most this many line segments (one draw call each) are drawn in a frame, over all lines.</summary>
        public int overlayLineMaxSegments = 400;
        /// <summary>The trade routes overlay draws a ribbon for the busiest this many pairs of towns, and only for pairs whose traffic (goods delivered, decaying daily) is at least the minimum.</summary>
        public int overlayTradePairs = 150;
        public float overlayTradeMinTraffic = 50f;
        // Town maps: defenders and loot follow the town (Settlements/TownMaps.cs)
        /// <summary>Raid points of a normal town defence: the middle of vanilla's 1150-1600.</summary>
        public float townMapBasePoints = 1375f;
        /// <summary>The garrison against what it regrows toward (war footing included, the pay cut not), bounded: a depleted town is no weaker than this, a reinforced one no stronger.</summary>
        public float townMapMinStrength = 0.7f;
        public float townMapMaxStrength = 1.1f;
        /// <summary>The faction's militarization (traits, permanent enemies) as it counts for defenders, bounded.</summary>
        public float townMapMilMin = 0.85f;
        public float townMapMilMax = 1.15f;
        /// <summary>A faction at war keeps this many times the defenders at home (the garrison's own war footing is already in the strength ratio).</summary>
        public float townMapWarFactor = 1.1f;
        /// <summary>Safety cap on the defenders' points (twice vanilla's most).</summary>
        public float townMapMaxPoints = 3200f;
        /// <summary>Market value of the loot never goes above this (vanilla: 1800).</summary>
        public float townMapMaxLoot = 3000f;
        /// <summary>Planned points below x: "a handful"; below y: "a company"; below z: "a strong garrison"; else "a fortress".</summary>
        public Vector3 townMapDefenderWords = new Vector3(1000f, 1300f, 1700f);
        // Town maps: the state a town's map shows (Settlements/TownMaps.cs, post pass)
        /// <summary>Food in the stockpiles of a town in famine is cut to this share on top of the thinning by stock.</summary>
        public float townFamineFoodFactor = 0.3f;
        /// <summary>The thinning of a stockpile never keeps less than this share of a commodity (before the famine cut).</summary>
        public float townMinStockScale = 0.05f;
        /// <summary>A commodity at this share of its target stock (or more) keeps the vanilla stockpile; below it the stockpile thins in proportion.</summary>
        public float townStockNormal = 1.3f;
        /// <summary>The most severe malnutrition famine defenders start with (0.4 would be the moderate stage).</summary>
        public float townMalnutritionMax = 0.25f;
        // Town maps: the aftermath of the colony's raid on a town's map (Settlements/TownMaps.cs, map removal)
        /// <summary>The share of a town's defenders lost on its map (dead, downed or gone) from which the raid counts: a scar, lost prosperity, a chronicle entry.</summary>
        public float v8LostThreshold = 0.3f;
        /// <summary>The prosperity a town loses to such a raid.</summary>
        public float v8ProsperityHit = 0.05f;
        // Friends inside (People/FriendsInside.cs): freed captives living in a hostile town thin its defence when the colony attacks it
        /// <summary>The share of a hostile town's defence each freed captive living there keeps away from the gate.</summary>
        public float friendsPerFigure = 0.12f;
        /// <summary>The most that all of them together keep away.</summary>
        public float friendsMaxShare = 0.25f;
        // Faiths (Factions/Faiths.cs, Ideology only): the mix of faiths in each town
        /// <summary>Each town and each faction recomputes its faith every this many simulated days (staggered, so a fraction of the towns steps each day).</summary>
        public int faithStepDays = 5;
        public int faithMaxPerTown = 3;
        /// <summary>The share below which a faith is not shown (inspect line, settlement tab).</summary>
        public float faithMinShare = 0.03f;
        /// <summary>The share below which a faith is erased from a town's mix at its step. Far below <see cref="faithMinShare"/>: a faith that gains a little each step settles at gain / pull, it must not be erased on the way.</summary>
        public float faithDropShare = 0.001f;
        /// <summary>Per step: the share of the rest of the town's mix the owner's faith takes. A steady gain g per step settles a foreign faith at about g / (pull × zeal).</summary>
        public float faithOwnerPull = 0.015f;
        /// <summary>Per step: gain from a neighbouring town whose majority faith differs, up to <see cref="faithDiffuseCap"/> in all; neighbours are towns within <see cref="faithDiffuseRange"/> tiles.</summary>
        public float faithDiffuse = 0.013f;
        public float faithDiffuseRange = 6f;
        public float faithDiffuseCap = 0.01f;
        /// <summary>Faith carried by a delivery of goods (scaled by its size), at most <see cref="faithTradeCap"/> per town between two steps.</summary>
        public float faithTrade = 0.015f;
        public float faithTradeCap = 0.01f;
        /// <summary>Share of a captured town that takes the conqueror's faith (doubled in a holy war).</summary>
        public float faithConquest = 0.1f;
        /// <summary>Unrest of a town whose people mostly follow another faith than its owner's (scaled by the owner's intolerance), at most <see cref="faithUnrestMax"/>.</summary>
        public float faithUnrest = 0.15f;
        public float faithUnrestMax = 0.3f;
        /// <summary>Drift per point of meme compatibility (the goodwill situations) between two factions' faiths.</summary>
        public float faithMemeScale = 0.002f;
        /// <summary>The faiths overlay changes a town's colour only when another faith leads the one shown by this much.</summary>
        public float overlayFaithHysteresis = 0.1f;
        // Faith at the colony (Faiths.MinorStep): minor faiths a faction takes up
        /// <summary>A foreign faith is taken up as a minor faith of a faction once it holds this share of its people (times the primary faith's intolerance, at most 1), and let go below <see cref="minorDropShare"/>.</summary>
        public float minorAdoptShare = 0.15f;
        public float minorDropShare = 0.08f;
        /// <summary>Most minor faiths the mod adds to one faction (ones the game gave it do not count).</summary>
        public int minorMax = 2;
        // Peoples (Settlements/Peoples.cs, Biotech only): the mix of xenotypes in each town. A steady gain g per step settles a foreign people at g / xenoOwnerPull.
        /// <summary>Each town recomputes its peoples every this many simulated days (staggered).</summary>
        public int xenoStepDays = 10;
        /// <summary>The most peoples a town keeps (clamped to 1..<see cref="Peoples.MaxEntries"/>).</summary>
        public int xenoMaxPerTown = 12;
        /// <summary>The share below which a people is not shown (inspect line, settlement tab, Factions page); display only.</summary>
        public float xenoMinShare = 0.02f;
        /// <summary>The share below which a people is erased from a town's mix at its step and at seeding, except the owner's own seed peoples. Far below what a gain builds up to.</summary>
        public float xenoDropShare = 0.00001f;
        /// <summary>Per step: the share of the gap to the owner's seed the mix closes.</summary>
        public float xenoOwnerPull = 0.01f;
        /// <summary>Per step: gain from a neighbouring town whose majority people differs, up to <see cref="xenoDiffuseCap"/> in all (range: <see cref="faithDiffuseRange"/>).</summary>
        public float xenoDiffuse = 0.002f;
        public float xenoDiffuseCap = 0.002f;
        /// <summary>People carried by a delivery of goods (the weight of the seller's mix, scaled by the delivery's size), at most <see cref="xenoTradeCap"/> per town between two steps.</summary>
        public float xenoTrade = 0.003f;
        public float xenoTradeCap = 0.01f;
        /// <summary>Share of a captured town that is the conqueror's majority people.</summary>
        public float xenoConquest = 0.08f;
        /// <summary>Weight of the neighbouring factions' peoples in a new town's seed (times the share of its neighbours that are foreign).</summary>
        public float xenoBorderBlend = 0.15f;
        // Tributaries (Story/Tributaries.cs): a conquered town kept as a free town allied to the colony
        /// <summary>Tributary records live at once (held towns, and towns that yielded and wait for the colonists to leave).</summary>
        public int tributaryMax = 6;
        /// <summary>Client factions ever generated in one game (a town that submits again reuses its faction and costs none).</summary>
        public int tributaryFactionBudget = 10;
        /// <summary>Ended records kept for the factions page, at most this many (and not beyond three years).</summary>
        public int tributaryHistoryMax = 24;
        /// <summary>The goodwill a new free town starts with towards the colony (held back by whatever caps it).</summary>
        public int tributaryStartGoodwill = 80;
        /// <summary>A yielded town with a live quest waits this long for it to end after its map is gone, then stays with its old masters.</summary>
        public int tributaryTransferWaitDays = 15;
        // Tribute and loyalty (Story/Tributaries.cs): lists are indexed by the rate (suspended, light, normal, heavy)
        /// <summary>Tribute accrues daily and is paid every this many days of tribute (the rate can also change once in this time).</summary>
        public int tributeIntervalDays = 15;
        /// <summary>The share of the town's daily income the colony takes, by rate.</summary>
        public List<float> tributeShare = new List<float> { 0f, 0.25f, 0.5f, 0.8f };
        /// <summary>The tributary term of the town's unrest target (it includes being a subject at all), by rate.</summary>
        public List<float> tributeUnrest = new List<float> { 0.05f, 0.17f, 0.29f, 0.52f };
        /// <summary>The share of its target garrison a tributary's faction pays for, by rate.</summary>
        public List<float> tributeGarrisonFunding = new List<float> { 1f, 1f, 0.9f, 0.75f };
        /// <summary>Tribute is never taken from the part of the client's treasury below this.</summary>
        public float tributeTreasuryReserve = 100f;
        /// <summary>The goods in one payment are worth at most this much silver.</summary>
        public float tributeGoodsMaxValue = 400f;
        /// <summary>A held town this restless warns the colony (at most every ten days), and above the revolt line it may rise, at this daily chance per point above it.</summary>
        public float tributaryWarnUnrest = 0.45f;
        public float tributaryRevoltUnrest = 0.55f;
        public float tributaryRevoltHazard = 0.2f;
        /// <summary>A town that rises goes back to its old masters with this chance (if they live and fight its client), else it breaks free.</summary>
        public float tributaryLiberateShare = 0.4f;
        /// <summary>Terms of the unrest target: defenders paid for, neglect, and a road to the colony.</summary>
        public float tributaryProtectedTerm = -0.10f;
        public float tributaryAbandonedTerm = 0.15f;
        public float tributaryRoadTerm = -0.03f;
        /// <summary>A gift to a held town costs this much silver per inhabitant.</summary>
        public float tributaryGiftPerCapita = 2f;
        /// <summary>Defenders a held town hires against a marching war band cost this much silver per point of garrison.</summary>
        public float tributaryDefenderSilverPerPoint = 2.5f;
        // Trade-route planner (Economy/TradePlanner.cs)
        /// <summary>The planner looks at this many of the nearest towns that can be reached and will trade.</summary>
        public int plannerTowns = 40;
        /// <summary>A known market is named in a price tooltip when it pays this much more (a fraction) than the one being traded with.</summary>
        public float marketBetterMargin = 0.1f;
        /// <summary>Path searches (a cold reachability check counts as one) the planner may make in a frame, or this many milliseconds, whichever comes first.</summary>
        public int plannerPathsPerFrame = 3;
        public float plannerPathMsPerFrame = 2f;
        /// <summary>"Where to sell" lists a good only where the player's sell price is at least this multiple of a normal price, and the town is within this many days.</summary>
        public float plannerMinSellFactor = 1.25f;
        public float plannerMaxDays = 20f;
        /// <summary>A trade route is listed when the estimated sell price at one town is at least this multiple of the buy price at the other (vanilla's own markup included).</summary>
        public float plannerMinProfit = 1.10f;
        // NPC raids (Systems/Military.cs)
        /// <summary>Days a fought-over town is left alone by NPC target choice; 0 = off.</summary>
        public int raidRestDays = 60;
        // Hired war bands (Story/HiredBands.cs)
        /// <summary>The share of the source town's garrison a hired band is made of, and the price: silver per point of strength (before the hirer's temper), at least the minimum.</summary>
        public float hireShare = 0.5f;
        public float hirePricePerPoint = 1.5f;
        public int hireMinPrice = 250;
        /// <summary>The least goodwill with the colony a faction needs to be hired.</summary>
        public int hireMinGoodwill = 0;
        /// <summary>Contracts under way (envoy out or band marching): at most this many in all, and per hired faction.</summary>
        public int hireMaxActive = 2;
        public int hireMaxPerHirer = 1;
        /// <summary>The share of the fee that comes back, once, when a band is called off before it fights.</summary>
        public float hireRefundShare = 0.5f;
        // Back the rising of an occupied town (Systems/Rising.cs)
        /// <summary>The price: this much silver, and this much more for each of the town's people.</summary>
        public float risingBaseSilver = 1000f;
        public float risingSilverPerHead = 3f;
        /// <summary>For this many days the silver adds this much to the unrest the town drifts toward.</summary>
        public int risingDays = 60;
        public float risingUnrest = 0.25f;
        /// <summary>When it rises: the goodwill asked of the occupier and of the founders, and the occupier's grudge.</summary>
        public int risingOccupierGoodwill = -20;
        public int risingFounderGoodwill = 10;
        public float risingGrudge = 30f;
        // Arms to the front (Economy/ArmsTrade.cs)
        /// <summary>Silver of arms per garrison point: a supply adds (supply / this) / (garrison + 10) to a town's defence, at most <see cref="armsDefenceCap"/>.</summary>
        public float armsSilverPerPoint = 20f;
        public float armsDefenceCap = 0.2f;
        /// <summary>A town keeps at most this many times the supply that reaches the cap.</summary>
        public float armsStoreFactor = 2f;
        /// <summary>The share of a town's supply used up by each battle at the town.</summary>
        public float armsBattleUse = 0.35f;
        /// <summary>The share of a supply kept each day while its owner is at war / at peace, and the amount below which it is gone.</summary>
        public float armsDecayWar = 0.98f;
        public float armsDecayPeace = 0.90f;
        public float armsFloor = 10f;
        /// <summary>The share of its market value medicine counts for (weapons count in full); deals under the minimum count for nothing.</summary>
        public float armsMedicineWeight = 0.5f;
        public float armsMinValue = 50f;
        /// <summary>Grudge per counted silver (at most <see cref="armsGrudgeMax"/> per deal and enemy) and counted silver per goodwill point lost (at most <see cref="armsGoodwillMax"/> actually lost).</summary>
        public float armsGrudgePerSilver = 0.01f;
        public float armsGrudgeMax = 30f;
        public float armsGoodwillPerSilver = 500f;
        public int armsGoodwillMax = 5;
        /// <summary>The cumulative sales to one side of a war (counted silver) that the chronicle notes, and what each side must have bought for "armed both sides".</summary>
        public List<float> armsChronicleThresholds = new List<float> { 1000f, 5000f, 15000f };
        public float armsBothSidesMin = 500f;
        public float plagueChance = 0.00025f;
        public int sickDays = 18;
        public int sickCureSilver = 40;
        public float silentShare = 0.5f;
        public int greyDays = 30;
        public int greyShutDays = 10;
        public int greyBanDays = 60;
        public float greyShare = 0.08f;
        public int greyMin = 12;

        // Drug epidemics (Economy/DrugTrade.cs)
        /// <summary>One addict in this many recovers each day; at most this share of a town's people can be hooked; the work a town loses per share hooked.</summary>
        public float drugRecoveryDays = 60f;
        public float drugShareMax = 0.25f;
        public float drugWorkLoss = 0.8f;
        /// <summary>Drug trouble shows from this share of the people hooked, and never under this many addicts.</summary>
        public float drugTroubleShare = 0.03f;
        public int drugTroubleMin = 5;
        /// <summary>An epidemic begins at this share and never under this many addicts; it is over under the second share.</summary>
        public float drugEpidemicShare = 0.10f;
        public int drugEpidemicMin = 12;
        public float drugOverShare = 0.02f;
        /// <summary>Per share hooked: what the unrest target gains (at most the second number, the same as an occupation), and in an epidemic the guards and the prosperity target the town loses.</summary>
        public float drugUnrest = 1.5f;
        public float drugUnrestMax = 0.45f;
        public float drugGuardLoss = 1f;
        public float drugProsperityLoss = 0.5f;
        /// <summary>What an epidemic costs the colony with the town's faction, once: goodwill (the most actually lost) and a grudge.</summary>
        public int drugGoodwill = 15;
        public float drugGrudge = 20f;
        /// <summary>The units of drugs one addict of an epidemic uses a day beyond the ordinary use, and the market value of medicine that cures one addict.</summary>
        public float drugDemand = 0.1f;
        public int drugCureSilver = 40;
        /// <summary>Sieges (<see cref="Sieges"/>): the smallest tier a war band camps before (1 = village), the camp's window in hours at that tier and what each tier above adds, and the share of a town's food each camped band eats per day.</summary>
        public int siegeMinTier = 1;
        public float siegeBaseHours = 24f;
        public float siegeHoursPerTier = 12f;
        public float siegeFoodDrainPerDay = 0.25f;
        /// <summary>Past its window, a band waiting on a town that has a map gives up after this many hours; an attack with no lord after this many ticks no longer holds the siege; after a fight the camp storms no sooner than this many hours.</summary>
        public float siegeMaxWaitHours = 120f;
        public int siegeEngagedTimeoutTicks = 2500;
        public float siegeResumeHours = 6f;
        /// <summary>A camp is broken below this share of the strength it had, or below this strength, or in panic flight.</summary>
        public float siegeBrokenShare = 0.6f;
        public float siegeBrokenMin = 30f;
        /// <summary>What breaking a siege earns: goodwill with the saved town's faction, the colony's fame there, war score on top of the strength killed.</summary>
        public int siegeReliefGoodwill = 12;
        public float siegeReliefFame = 0.1f;
        public float siegeReliefScoreBonus = 30f;
        /// <summary>Credited reliefs per war (per attacker and defender without a war record), and how long a pair-keyed credit is remembered.</summary>
        public int siegeCreditsPerWar = 2;
        public int siegeCreditWindowDays = 120;
        /// <summary>March alerts: a town counts as a friend's from this goodwill (or an ally), within this many tiles of the colony; one alert (and one camp message) per town in this many hours, at most this many alerts a game day.</summary>
        public int siegeAlertMinGoodwill = 40;
        public float siegeAlertRange = 25f;
        public float siegeAlertGapHours = 24f;
        public int siegeAlertMaxPerDay = 4;
        /// <summary>
        /// Threats to towns (<see cref="TownThreats"/>). The chance per day of the one roll for all towns within this many tiles of a colony; the chances per day of any other town,
        /// before its land and its riches count (they also weigh the towns and kinds near the colony); the days a town rests between two threats, counted from start to start; the
        /// free days after the first live day of a save; the most threats open at once in the world, and of those the most far from the colony. All at the frequency 1x of the settings.
        /// </summary>
        public float threatNearChance = 0.0333f;
        public float threatNearRange = 25f;
        public float threatManhunterChance = 0.0012f;
        public float threatInsectChance = 0.0014f;
        public float threatMechanoidChance = 0.0002f;
        public int threatRestDays = 60;
        public int threatFreeDays = 15;
        public int threatMaxOpen = 3;
        public int threatMaxOpenFar = 2;
        /// <summary>What a won fight costs, times the attackers' strength over the defence: shares of the garrison and of the people. Then each kind: its hours, and what a lost fight costs.</summary>
        public float threatWonGarrison = 0.3f;
        public float threatWonPeople = 0.01f;
        /// <summary>
        /// The colony helps a town (<see cref="HelpMaps"/>). It is thanked when it did this share of the damage to the attackers or more: goodwill with the town's faction, fame in the town,
        /// at most this many times for each faction in this many days. Stray shots at the town with an attacker this near are forgiven up to so much goodwill in one visit.
        /// </summary>
        public float threatThanksShare = 0.2f;
        public int threatThanksGoodwill = 12;
        public float threatThanksFame = 0.1f;
        public int threatThanksMax = 2;
        public int threatThanksDays = 120;
        public int threatForgiven = 30;
        public float threatForgivenRange = 8f;
        public TownThreatTuning threatManhunters = new TownThreatTuning { warnHours = 24f, fightHours = 24f, people = 0.03f, garrison = 0.5f, food = 0.1f, prosperity = 0.05f, scar = 0.2f };
        public TownThreatTuning threatInsects = new TownThreatTuning { warnHours = 48f, fightHours = 72f, people = 0.05f, garrison = 0.6f, food = 0.35f, prosperity = 0.1f, scar = 0.4f };
        public TownThreatTuning threatMechanoids = new TownThreatTuning { warnHours = 36f, fightHours = 24f, people = 0.08f, garrison = 0.7f, food = 0.15f, prosperity = 0.15f, scar = 0.6f };
        /// <summary>Military aid from a real town (Incidents/MilitaryAid.cs): at most this share of the town's garrison, and never below this share of its target garrison; below this many points the town cannot answer; reach in tiles on foot (below industrial) and otherwise; the held town's unrest rises by this times the share of its garrison taken.</summary>
        public float aidShare = 0.75f;
        public float aidReserve = 0.3f;
        public float aidMinPoints = 100f;
        public float aidReachFoot = 10f;
        public float aidReachAir = 40f;
        public float aidLevyUnrest = 0.2f;
        /// <summary>Request trader from a town (Incidents/RequestedTraders.cs): towns of the faction within this many tiles are offered, at most this many.</summary>
        public float traderRequestReach = 30f;
        public int traderRequestMaxTowns = 6;
        /// <summary>The caravan estimate (CaravanEta): ticks to cross a tile (vanilla's default), the detour, terrain and night-rest factor on top, and the share of the time to the storm a caravan may take to count as in time.</summary>
        public float caravanEtaTicksPerTile = 3300f;
        public float caravanEtaFactor = 1.95f;
        public float caravanEtaInTimeShare = 0.8f;
        /// <summary>Reclaim wars (Factions/Claims.cs): the daily goodwill drift a claimant adds against the holder of its towns (none while a ruler's vow against it already gives -0.3); the factor on the claimant's chance to declare war on the holder (none on top of a vow's x2); the factor on a claimed town's weight in its claimant's target choice (on top of a vow's x2); the weight of a ruler's goal to take them back, times conquer temperament times min(2, claimed towns).</summary>
        public float reclaimDrift = 0.2f;
        public float reclaimWarFactor = 1.2f;
        public float reclaimTargetFactor = 2f;
        public float reclaimGoalWeight = 0.5f;
        /// <summary>War endings (Factions/Diplomacy.cs): a war with no battle at all ends in peace after this many days
        /// (0 = off); the same pair cannot begin a new announced war within this many days of one ending (0 = off).</summary>
        public int warStalemateDays = 30;
        public int warStalemateRestDays = 10;
        public int warRedeclareDays = 15;
        /// <summary>Ruler death: the yearly chance at age 55 and at age 80 (Gompertz between and beyond; none below <c>rulerDeathMinAge</c>); 0 = rulers do not die of age. Fall rule: a history of fewer years than <c>fallGraceFullYears</c> has no last-town fall at all, a longer one has none in its first <c>max(fallGraceMinYears, min(fallGraceMaxYears, years / 3))</c> years; history never leaves fewer living factions than the larger of <c>minLivingFactions</c> and this share of those it started with.</summary>
        public float rulerDeathAt55 = 0.01f;
        public float rulerDeathAt80 = 0.12f;
        public int rulerDeathMinAge = 45;
        public int fallGraceFullYears = 10;
        public int fallGraceMaxYears = 10;
        public int fallGraceMinYears = 5;
        public int minLivingFactions = 4;
        public float minLivingShare = 0.6f;
        /// <summary>Collapse: a faction that lost this share of its towns (of at least <c>collapseMinTowns</c>) within <c>collapseWindowYears</c>, or its capital while that share of its towns is in famine, loses an age (tech bonus - 1, progress 0) and enters a dark age of <c>darkAgeMinYears..darkAgeMaxYears</c> in which it learns <c>darkAgeLearnFactor</c> as fast; 0 share = no collapse.</summary>
        public float collapseTownShare = 0.4f;
        public int collapseMinTowns = 3;
        public int collapseWindowYears = 5;
        public float collapseFamineShare = 0.5f;
        public int darkAgeMinYears = 15;
        public int darkAgeMaxYears = 30;
        public float darkAgeLearnFactor = 0.3f;
        /// <summary>Slow decay: prosperity under <c>decayProsperity</c> for <c>decayYears</c> in a row drains the faction's progress, and then an age; 0 years = no decay.</summary>
        public float decayProsperity = 0.25f;
        public int decayYears = 5;
        /// <summary>Eras (the world's mean know-how, hysteresis in years; a Dark age when it fell this much within 20 years).</summary>
        public int eraHysteresisYears = 10;
        public float eraDarkDrop = 0.4f;
        /// <summary>Anti-snowball: the unrest target of a town rises by this x (towns - cap) / cap of a faction over its expansion cap; a faction holding more than <c>coalitionShare</c> of the towns draws a daily goodwill drift of <c>coalitionDrift</c> from every other faction, and the rebellion gap is <c>rebellionGapTopYears</c> then (0 = off).</summary>
        public float overstretchUnrest = 0.15f;
        public float coalitionShare = 0.15f;
        public float coalitionDrift = 0.15f;
        public int rebellionGapTopYears = 1;
        /// <summary>An occupied town whose founders fell may rise as a restored faction of their kind, at this factor on the uprising chance; 0 = never.</summary>
        public float restoredRiseFactor = 0.5f;
        /// <summary>Legend records kept at most (Story/LegendRecords.cs); a war counts as a milestone from this many towns changed or years long.</summary>
        public int maxLegendRecords = 3000;
        public int legendWarYears = 3;
        /// <summary>Choose a side (Story/Sides.cs): goodwill with the side taken, goodwill lost with its enemy, the enemy's grudge; stepping back: goodwill lost with the side left and its grudge.</summary>
        public int sideGoodwill = 20;
        public int sideEnemyGoodwill = 40;
        public float sideGrudge = 30f;
        public int sideBackGoodwill = 20;
        public float sideBackGrudge = 20f;
        /// <summary>The coalition's threshold is the larger of <c>coalitionShare</c> and this x 1 / (living factions), so a normal world does not stand against its biggest faction from the first year; 0 = the plain share.</summary>
        public float coalitionRelative = 2.25f;
        // World traffic
        /// <summary>NPC travellers: a faction's daily chance to send some at Normal (the level makes it that many tries, never certain), most live visits per faction at Normal (the traffic level scales it), least goodwill with the town visited, goodwill an arrival adds, arrivals per pair per quarter that count, and the reach in tiles.</summary>
        public float npcVisitorChance = 0.7f;
        public int npcVisitorFactionCap = 1;
        public int npcVisitorMinGoodwill = 20;
        public float npcVisitorGoodwill = 0.4f;
        public int npcVisitorPairCap = 4;
        public float npcVisitorRange = 18f;
        /// <summary>Random towns of a faction tried for one with a friendly town in reach, when a visit is rolled.</summary>
        public int npcVisitorOriginTries = 4;
        /// <summary>Visits never add goodwill to a pair already at this much (the alliance gate is 45), and at most this many visits per quarter reach the Chronicle world-wide.</summary>
        public int npcVisitorGoodwillCeiling = 40;
        public int npcVisitorChronicleCap = 3;
        /// <summary>The chance a group that leaves the colony, or a traveller that reached its town, walks on to one more friendly town close by before going home (Parties/NextStop.cs).</summary>
        public float nextStopChance = 0.7f;
        /// <summary>Tiles added to the merchants' reach between towns joined by a finished road (Busy and above, live only).</summary>
        public float npcRoadRangeBonus = 6f;
        /// <summary>Slots kept for war bands, settlers and envoys: peaceful launches stop this many (or a quarter of the cap, if smaller) below the player's reserve.</summary>
        public int reservedForPolitics = 10;
        /// <summary>Milliseconds of path searching a tick may spend before the rest of its path requests wait for the next tick (at least one is always served).</summary>
        public float pathBudgetMs = 3f;
        /// <summary>Figures (People/Figures.cs): smallest band a warlord crowns and rides — this many humanlike fighters and raid points
        /// (spotted dispatches reach only ~300; the raid-beacon threat floor is 500); smaller bands arrive without one.</summary>
        public int warlordMinFighters = 5;
        public float warlordMinPoints = 500f;
        /// <summary>Where a raid sets out from (Bridge.RaidSource): each raid a town sent at the player in the last raidSourceMemoryDays days multiplies its weight by raidSourceRepeatFactor; 1 disables it.</summary>
        public int raidSourceMemoryDays = 15;
        public float raidSourceRepeatFactor = 0.25f;
        /// <summary>Fewer raid points than this march as a raiding party; 0 or less disables it.</summary>
        public float smallRaidMaxPoints = 300f;
        /// <summary>Fewer (estimated) fighters than this march as a raiding party; 0 or less disables it.</summary>
        public int smallRaidMaxFighters = 3;
        /// <summary>Trade requests that read the world (Incidents/TradeRequests.cs): a town counts as short of a commodity from this price factor; a short town weighs 1 + this x (its worst price factor above that) in the town pick; filling a request raises the colony's fame in the town by questFame.</summary>
        public float questShortAt = 1.15f;
        public float questTownWeight = 10f;
        public float questFame = 0.1f;
        /// <summary>Hostages (Story/Hostages.cs): days between a held warlord's, ruler's or ruler's kin's ransom offers; each offer asks 1 + hostageRansomGrowth x (offers so far) times the first, at most hostageRansomMaxFactor; days until their town sends a rescue band (again for each one), at most hostageRescueMax of them; the chance that a rescue band's arrival sparks a prison break.</summary>
        public int hostageOfferDays = 15;
        public float hostageRansomGrowth = 0.25f;
        public float hostageRansomMaxFactor = 2f;
        public int hostageRescueDays = 30;
        public int hostageRescueMax = 2;
        public float hostageBreakoutChance = 0.5f;
        /// <summary>Colonists abroad (Story/Abroad.cs): the goodwill a town must have to be offered; days of a teaching and of a learning stay; the teacher's least level, the share of an age per level and per age of gap (at most abroadTeachMax), days before the same faction is taught again; goodwill and fame for a taught town; experience per day abroad and the flat bonus for a full stay; food and rest are at most this when they come home.</summary>
        public int abroadMinGoodwill = 25;
        public int abroadTeachDays = 10;
        public int abroadLearnDays = 15;
        public int abroadTeachMinLevel = 6;
        public float abroadTeachPerLevel = 0.01f;
        public float abroadTeachMax = 0.2f;
        public int abroadTeachCooldownDays = 30;
        public int abroadTeachGoodwill = 10;
        public float abroadTeachFame = 0.15f;
        public float abroadLearnXpPerDay = 1500f;
        public float abroadLearnXpFlat = 1000f;
        public float abroadBackNeedMax = 0.4f;
        /// <summary>Fighters on contract or defending home. Whole percentages, wounds take the remainder.
        /// Ordinary weapon damage per second (ranged after weapon accuracy), mean sharp/blunt coverage,
        /// and the share of the fighter's score retained when the defenders lose.</summary>
        public int fighterWorstUnhurt = 40, fighterWorstDead = 20;
        public int fighterNormalUnhurt = 70, fighterNormalDead = 5;
        public int fighterBestUnhurt = 85, fighterBestDead = 1;
        /// <summary>Garrison gained from a mercenary at the same three scores as the battle odds.</summary>
        public float fighterWorstHelp = 20f, fighterNormalHelp = 40f, fighterBestHelp = 60f;
        public float fighterRangedDps = 4.76f, fighterMeleeDps = 6f, fighterArmour = 0.30f;
        public float fighterLostFactor = 0.5f;
        /// <summary>The call home: days a guard waits at the town; the share of the town's defence per level of the better of Shooting and Melee, and its cap over all guards there; goodwill and fame when the town held.</summary>
        public int callHomeMaxDays = 6;
        public float callHomeFactorPerLevel = 0.0125f;
        public float callHomeFactorCap = 0.25f;
        public int callHomeGoodwill = 8;
        public float callHomeFame = 0.2f;
        /// <summary>Bounties on named people (Story/Bounties.cs): the daily chance of a posting, days between postings, records open at once, days an offer stands, days to hand a captive over, the reward as a share of the colony's threat points (and its floor, ceiling and the share of the poster's treasury it may cost), goodwill for a payment, the poster's least goodwill, and how far from the colony (tiles, as a neighbourhood radius) target and poster lie.</summary>
        public float bountyChancePerDay = 0.1f;
        public int bountyGapDays = 20;
        public int bountyMaxOpen = 2;
        public int bountyDays = 60;
        public int bountyHandOverDays = 15;
        public float bountyThreatFactor = 0.8f;
        public int bountyMin = 300;
        public int bountyMax = 3000;
        public float bountyTreasuryShare = 0.3f;
        public int bountyGoodwill = 10;
        public int bountyMinGoodwill = 0;
        public float bountyRange = 20f;
        /// <summary>Return of the war dead (Story/WarDead.cs): days a request for a fallen figure's body stands, requests open at once, goodwill for a body returned that the colony did not kill, the most grudge it eases, home town fame.</summary>
        public int warDeadDays = 60;
        public int warDeadMaxOpen = 4;
        public int warDeadGoodwill = 10;
        public float warDeadGrudgeRelief = 15f;
        public float warDeadFame = 0.2f;
        public int courierBaseSilver = 40;
        public float courierSilverPerLoadTile = 2f;
        /// <summary>Bandit camps (Parties/Camps.cs): a pirate town's daily chance (with surplus) to send a band to camp, when it lies within banditNearRadius tiles of a colony and when it does not; the colony day the pity camp comes (none has come yet, a town is near); camps near a colony and in the world at most; the band's points and the days it camps; what an ambush weighs against a party (its escort at least banditEscortFloor, times banditEscortWeight) and the least a merchant party must carry to be stopped; the most silver-equivalent loot set on a camp's map; how far a clearing band sets out from and its daily chance.</summary>
        public float banditSpawnChanceNear = 0.10f;
        public float banditSpawnChanceFar = 0.003f;
        public int banditPityDay = 12;
        public int banditMaxCamps = 2;
        public int banditMaxWorld = 6;
        public float banditNearRadius = 40f;
        public float banditStrengthMin = 60f;
        public float banditStrengthMax = 160f;
        public int banditCampDaysMin = 6;
        public int banditCampDaysMax = 10;
        public float banditEscortFloor = 20f;
        public float banditEscortWeight = 1f;
        public float banditMinLoot = 30f;
        public float banditLootMax = 2500f;
        public float banditClearRadius = 20f;
        public float banditClearChance = 0.15f;
        /// <summary>Bandit camps: how far from its town a camp may pick a tile on observed traffic (tiles), how many days a tile's traffic is remembered, and the most a new camp takes along from its town's stock (silver value).</summary>
        public float banditTrafficReach = 30f;
        public int banditTrafficDays = 6;
        public float banditPurseValue = 200f;
        /// <summary>The toll of a bandit camp (Parties/Tolls.cs): the share of what a caravan carries, the least it asks (and the least worth a stop), the most as a base and per point of the camp's strength, how much more goods must be worth than the silver they stand for, and the camp's strength one fighter of the caravan makes up for.</summary>
        public float banditTollShare = 0.08f;
        public int banditTollMin = 50;
        public float banditTollBase = 100f;
        public float banditTollPerStrength = 4f;
        public float banditTollGoodsFactor = 1.25f;
        public float banditTollPointsPerFighter = 30f;
        // The Reeve (specs/storyteller-reeve.md section 5): the commerce rate's knobs. Without ties the comp gives the base,
        // Cassandra's counts. With ties it starts from those plus what Neighbours would send, and goes up to the ceiling
        // (Reeve.VisitsPerYear). The plan reeve-odds measures what that is at 300 landings.
        /// <summary>Cassandra's baseIncidentsPerYear for the trader and the visitor slot (Storytellers.xml:368, :377).</summary>
        public float reeveCommerceTradersPerYear = 5f;
        public float reeveCommerceVisitorsPerYear = 4f;
        /// <summary>The ceiling at full connectedness.</summary>
        public float reeveCommerceMaxTradersPerYear = 12f;
        public float reeveCommerceMaxVisitorsPerYear = 8f;
        /// <summary>What the ties must add up to for the ceiling.</summary>
        public float reeveConnectednessTarget = 1f;
        /// <summary>The town score that adds 1. A score is a daily chance: about 0.02 for a neutral village, 0.2 for a good friend near by with a pact and a road.</summary>
        public float reeveScoreTarget = 0.5f;
        /// <summary>Added per road-joined eligible town, per trade-link-bearing eligible faction.</summary>
        public float reeveRoadTerm = 0.4f;
        public float reeveLinkTerm = 0.1f;
        /// <summary>The share a war near by takes from the towns of a faction in it: from the traders they send and from what they add to the ties. Near by: the enemy has a town in reach too.</summary>
        public float reeveWarPenalty = 0.5f;
    }

    [DefOf]
    public static class LWDefOf
    {
        public static LivingWorldTuningDef LW_Tuning;
        public static CommodityDef LW_Food;
        public static CommodityDef LW_Weapons;
        public static CommodityDef LW_Medicine;
        public static CommodityDef LW_Drugs;

        static LWDefOf() => DefOfHelper.EnsureInitializedInCtor(typeof(LWDefOf));
    }

    [DefOf]
    public static class LWChronicleDefOf
    {
        public static ChronicleEventDef LW_Unknown;
        public static ChronicleEventDef LW_SettlementGrew;
        public static ChronicleEventDef LW_SettlementShrank;
        public static ChronicleEventDef LW_Famine;
        public static ChronicleEventDef LW_LeaderChanged;
        public static ChronicleEventDef LW_WarBandMarches;
        /// <summary>The march of a raid below the war-band bar.</summary>
        public static ChronicleEventDef LW_RaidingPartyMarches;
        public static ChronicleEventDef LW_RaidEnded;
        public static ChronicleEventDef LW_WarDeclared;
        public static ChronicleEventDef LW_WarBegan;
        public static ChronicleEventDef LW_JoinedWar;
        /// <summary>The colony chose a side in a war, and stepped back from it (Story/Sides.cs).</summary>
        public static ChronicleEventDef LW_PlayerTookSide;
        public static ChronicleEventDef LW_PlayerSteppedBack;
        public static ChronicleEventDef LW_PeaceMade;
        public static ChronicleEventDef LW_AllianceFormed;
        public static ChronicleEventDef LW_WarEnded;
        public static ChronicleEventDef LW_FactionDefeated;
        public static ChronicleEventDef LW_SettlementRazed;
        public static ChronicleEventDef LW_SettlementCaptured;
        public static ChronicleEventDef LW_SurvivorsSent;
        public static ChronicleEventDef LW_SettlementPlundered;
        public static ChronicleEventDef LW_AttackRepelled;
        public static ChronicleEventDef LW_SettlementFounded;
        public static ChronicleEventDef LW_RuinResettled;
        public static ChronicleEventDef LW_ExpeditionLost;
        public static ChronicleEventDef LW_RuinExplored;
        public static ChronicleEventDef LW_StoryBegins;
        public static ChronicleEventDef LW_WarlordFell;
        public static ChronicleEventDef LW_FeudSworn;
        public static ChronicleEventDef LW_NewHouse;
        public static ChronicleEventDef LW_FigureRenowned;
        public static ChronicleEventDef LW_FigureRetired;
        public static ChronicleEventDef LW_FeudAvenged;
        public static ChronicleEventDef LW_FeudEnded;
        public static ChronicleEventDef LW_FeudBroken;
        public static ChronicleEventDef LW_FeudSettled;
        public static ChronicleEventDef LW_FigureDied;
        public static ChronicleEventDef LW_GuestHeirKilled;
        public static ChronicleEventDef LW_GuestHeirDied;
        public static ChronicleEventDef LW_GuestHeirRules;
        public static ChronicleEventDef LW_ColonistTaken;
        public static ChronicleEventDef LW_ColonistRansomed;
        public static ChronicleEventDef LW_ColonistStayed;
        public static ChronicleEventDef LW_ColonistFreed;
        public static ChronicleEventDef LW_MournerVisited;
        public static ChronicleEventDef LW_FigureJoined;
        public static ChronicleEventDef LW_ColonistWentHome;
        public static ChronicleEventDef LW_FigureCaptured;
        public static ChronicleEventDef LW_GuestsPraised;
        public static ChronicleEventDef LW_GuestsComplained;
        public static ChronicleEventDef LW_WarBandIntercepted;
        public static ChronicleEventDef LW_RaidingPartyIntercepted;
        /// <summary>An intercepted party whose marching kind could not be resolved.</summary>
        public static ChronicleEventDef LW_ArmedPartyIntercepted;
        public static ChronicleEventDef LW_AidDelivered;
        public static ChronicleEventDef LW_Plague;
        public static ChronicleEventDef LW_SicknessBegan, LW_SicknessOver, LW_PatientDied, LW_PatientHome;
        public static ChronicleEventDef LW_TownSilent, LW_GreyOutbreak;
        public static ChronicleEventDef LW_Blight;
        public static ChronicleEventDef LW_GreatFair;
        public static ChronicleEventDef LW_FairPlanned;
        public static ChronicleEventDef LW_MerchantsSetOut;
        public static ChronicleEventDef LW_VisitorsSetOut;
        public static ChronicleEventDef LW_PrisonerTaken;
        public static ChronicleEventDef LW_TributeCame;
        public static ChronicleEventDef LW_Rebellion;
        public static ChronicleEventDef LW_TownLiberated;
        public static ChronicleEventDef LW_RisingBacked;
        public static ChronicleEventDef LW_PlayerDestroyedSettlement;
        public static ChronicleEventDef LW_RulerFell;
        public static ChronicleEventDef LW_WarRequestDone;
        public static ChronicleEventDef LW_PlayerPeace;
        public static ChronicleEventDef LW_RulerVow;
        public static ChronicleEventDef LW_RulerGoalDone;
        public static ChronicleEventDef LW_RulerNewGoal;
        public static ChronicleEventDef LW_RulerVisited;
        public static ChronicleEventDef LW_PrisonerRansomed;
        public static ChronicleEventDef LW_KnowHowGained;
        public static ChronicleEventDef LW_NewPeopleArrive;
        public static ChronicleEventDef LW_CommissionDelivered;
        public static ChronicleEventDef LW_TradeRequestFilled;
        public static ChronicleEventDef LW_PrisonerDied;
        public static ChronicleEventDef LW_PrisonerReleased;
        public static ChronicleEventDef LW_RulerGoalAbandoned;
        public static ChronicleEventDef LW_PlayerEnvoyKilled;
        public static ChronicleEventDef LW_PlayerCallToArms;
        public static ChronicleEventDef LW_PlayerTributePaid;
        public static ChronicleEventDef LW_PlayerTributeRefused;
        public static ChronicleEventDef LW_PlayerHiredBand;
        public static ChronicleEventDef LW_RoadJoined;
        public static ChronicleEventDef LW_ColonyRoadJoined;
        public static ChronicleEventDef LW_FaithTookRoot;
        public static ChronicleEventDef LW_FaithTolerated;
        public static ChronicleEventDef LW_ColonyFaithForbidden;
        public static ChronicleEventDef LW_PlayerTookTown;
        public static ChronicleEventDef LW_ColonyRaidedTown;
        public static ChronicleEventDef LW_FriendsInside;
        public static ChronicleEventDef LW_AllyCameToAid;
        public static ChronicleEventDef LW_AllyFellForColony;
        public static ChronicleEventDef LW_HostagePeace;
        public static ChronicleEventDef LW_HostageEscaped;
        public static ChronicleEventDef LW_HostageSold;
        public static ChronicleEventDef LW_TributaryLost;
        public static ChronicleEventDef LW_TributaryReleased;
        public static ChronicleEventDef LW_TributaryRevolted;
        public static ChronicleEventDef LW_TributaryAbandoned;
        public static ChronicleEventDef LW_TributaryStoodWith;
        public static ChronicleEventDef LW_ColonyArmedSide;
        public static ChronicleEventDef LW_ColonyFell;
        public static ChronicleEventDef LW_ColonyArmedBothSides;
        public static ChronicleEventDef LW_ColonyBrokeSiege;
        public static ChronicleEventDef LW_DrugEpidemic;
        public static ChronicleEventDef LW_DrugEpidemicOver;
        public static ChronicleEventDef LW_SettlementReclaimed;
        public static ChronicleEventDef LW_ColonyTaught;
        public static ChronicleEventDef LW_ColonyDefended;
        public static ChronicleEventDef LW_BountyPaid;
        public static ChronicleEventDef LW_BountyHandedOver;
        public static ChronicleEventDef LW_WarDeadReturned;
        public static ChronicleEventDef LW_FeudLaidToRest;
        public static ChronicleEventDef LW_BanditCamp;
        public static ChronicleEventDef LW_BanditCampBroken;
        public static ChronicleEventDef LW_TollPaid;
        public static ChronicleEventDef LW_RulerDied;
        public static ChronicleEventDef LW_FactionCollapsed;
        public static ChronicleEventDef LW_TechLost;
        public static ChronicleEventDef LW_EraChanged;
        public static ChronicleEventDef LW_FactionRestored;
        public static ChronicleEventDef LW_NpcVisit;
        public static ChronicleEventDef LW_ColonySavedTown;
        public static ChronicleEventDef LW_ThreatHeld;
        public static ChronicleEventDef LW_ThreatLost;

        static LWChronicleDefOf() => DefOfHelper.EnsureInitializedInCtor(typeof(LWChronicleDefOf));
    }

    public static class Tuning
    {
        public static LivingWorldTuningDef T => LWDefOf.LW_Tuning;

        private static bool? inert;

        /// <summary>
        /// Tests only (LIVINGWORLD_P1_INERT=1 in an autotest run): every deep-history behaviour is off (the old last-town
        /// rule, no ruler deaths and age sync, no collapse, decay, eras, anti-snowball or restored faction, no legend
        /// records, no extra checksum in the determinism log), so a run reproduces the pre-deep-history golden.
        /// </summary>
        public static bool Inert => inert ??= Testing.AutoTest.Active && System.Environment.GetEnvironmentVariable("LIVINGWORLD_P1_INERT") == "1";
    }
}
