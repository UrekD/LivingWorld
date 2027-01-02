<a name="modding-tuning"></a>

# Change simulation values with XML

Load your mod after Living World (`UrekD.LivingWorld`). Save this example as `Patches/RoadsAndGrowth.xml` in your mod. It cuts the work per road link by a third and raises the base daily growth rate from 0.4% to 0.6%.

Check `Mods/LivingWorld/Defs/Core/Tuning.xml` before you patch. Use `PatchOperationReplace` for a field already there, like `roadWorkPerEdge`. Use `PatchOperationAdd` for a field that uses its C# default, like `baseGrowthPerDay`. Avoid redefining the whole `LW_Tuning` def.

```xml
<Patch>
  <Operation Class="PatchOperationReplace">
    <xpath>Defs/LivingWorld.LivingWorldTuningDef[defName="LW_Tuning"]/roadWorkPerEdge</xpath>
    <value><roadWorkPerEdge>30000</roadWorkPerEdge></value>
  </Operation>
  <Operation Class="PatchOperationAdd">
    <xpath>Defs/LivingWorld.LivingWorldTuningDef[defName="LW_Tuning"]</xpath>
    <value><baseGrowthPerDay>0.006</baseGrowthPerDay></value>
  </Operation>
</Patch>
```

## Reading the tables

The simulation's numeric settings are XML defs. The defaults below are the shipped values in `Mods/LivingWorld/Defs/`; where a def omits a field, the C# fallback in `Core/Defs.cs` is used. Unqualified names are `LivingWorldTuningDef` fields. `commodity.` means `CommodityDef`, `tier.` means `SettlementTierDef`, `trait.` means the inherited `TemperamentDef`, `ruler.` means `RulerTraitDef`, and `chronicle.` means `ChronicleEventDef`.

For trait rows, `F:` lists faction traits in `FactionTraits.xml` and `R:` lists ruler traits in `RulerTraits.xml` (the `LW_Ruler_` prefix is shortened). Only values different from the fallback `1` are listed; unlisted defs use `1`. Display text, colours, defNames, internal IDs and performance-only overlay settings are deliberately omitted. Fields with no production reader are omitted too. Curve pairs are `(tech level, multiplier)`; null means multiplier `1`.

## Wars

| field | default | what a player notices when it goes up |
|---|---|---|
| `trait.warPropensity` | 1; F: Warlike 1.6, Peaceful 0.5, Expansionist 1.2, Treacherous 1.2, Zealous 1.25, Marauders 1.5; R: Ambitious 1.25, Cautious 0.7, Cruel 1.2, Warlike 1.4, Peaceable 0.6 | More NPC wars and expeditions; fewer peace offers are accepted. |
| `trait.treatyKeeping` | 1; F: Peaceful 1.3, Honorable 1.6, Treacherous 0.5; R: Cautious 1.15, Generous 1.1, Cruel 0.8, Just 1.3, Peaceable 1.2 | More allies join you; fewer treaties are broken. |
| `trait.playerTolerance` | 1; F: Warlike 0.85, Peaceful 1.15, Isolationist 0.85, Honorable 1.1, Zealous 0.9; R: Greedy 0.9, Generous 1.25, Cruel 0.8, Just 1.1, Paranoid 0.85 | Your peace offers are accepted more often. |
| `trait.expansion` | 1; F: Expansionist 1.8, Isolationist 0.5; R: Ambitious 1.3, Builder 1.4 | More settlers, frontier expeditions and town captures. |
| `trait.militarization` | 1; F: Warlike 1.3, Peaceful 0.8, Disciplined 1.4, Marauders 1.4; R: Warlike 1.2, Paranoid 1.25 | Stronger war bands and larger target garrisons. |
| `ruler.conquerWeight` | 1; R: Ambitious 2, Cautious 0.4, Greedy 1.2, Just 0.7, Warlike 1.8, Peaceable 0.3 | More ruler goals to take towns. |
| `ruler.avengeWeight` | 1; R: Generous 0.6, Cruel 2, Just 1.2, Peaceable 0.5, Paranoid 1.5 | More ruler goals to avenge a grudge. |
| `ruler.prosperWeight` | 1; R: Ambitious 0.6, Cautious 1.5, Greedy 1.6, Warlike 0.5, Peaceable 1.8, Builder 1.2 | More ruler goals to improve towns. |
| `ruler.expandWeight` | 1; R: Ambitious 1.5, Builder 2 | More ruler goals to found towns. |
| `reclaimDrift` | 0.2 | A claimant's goodwill against the holder falls faster. |
| `reclaimWarFactor` | 1.2 | A claimant's chance to declare war on the holder rises. |
| `reclaimTargetFactor` | 2 | A claimed town weighs more in the claimant's target choice. |
| `reclaimGoalWeight` | 0.5 | The ruler is more likely to choose a goal to take the towns back. |
| `warStalemateDays` | 30 | A war with no battle lasts longer before peace; 0 disables it. |
| `warRedeclareDays` | 15 | The same pair cannot begin a new announced war for longer after one ends; 0 disables it. |
| `coalitionShare` | 0.15 | More towns are needed before the biggest faction draws a coalition. |
| `coalitionDrift` | 0.15 | Other factions' goodwill against the dominant faction falls faster. |
| `coalitionRelative` | 2.25 | The relative part of the coalition threshold rises; 0 uses only the plain share. |
| `rebellionGapTopYears` | 1 | The shortened gap between rebellions lasts longer while one faction holds a coalition; 0 disables the shortened gap. |
| `restoredRiseFactor` | 0.5 | An occupied town whose founders fell is more likely to rise as a restored faction; 0 prevents this. |
| `hireShare` | 0.5 | A hired band contains a larger share of the source garrison. |
| `hirePricePerPoint` | 1.5 | The fee per point of strength rises before the hirer's temper. |
| `hireMinPrice` | 250 | The minimum fee rises. |
| `hireMinGoodwill` | 0 | More goodwill with the colony is required to hire a faction. |
| `hireMaxActive` | 2 | More contracts can be under way at once. |
| `hireMaxPerHirer` | 1 | More contracts can be under way for each hired faction. |
| `hireRefundShare` | 0.5 | More of the fee comes back when a band is called off before fighting. |
| `risingBaseSilver`, `risingSilverPerHead` | 1000, 3 | Backing the rising of an occupied town costs more: a base, and more for each of its people. |
| `risingDays`, `risingUnrest` | 60, 0.25 | The silver works longer, and stirs the town more. |
| `risingOccupierGoodwill`, `risingFounderGoodwill`, `risingGrudge` | -20, 10, 30 | What the colony loses with the occupier and gains with the founders when the town rises, and the occupier's grudge. |

## Raids

| field | default | what a player notices when it goes up |
|---|---|---|
| `townMapBasePoints` | 1375 | Normal town defenders have more raid points before tier, strength, militarization and war factors. |
| `townMapMinStrength` | 0.7 | The lower garrison-strength clamp rises, strengthening depleted towns. |
| `townMapMaxStrength` | 1.1 | The upper garrison-strength clamp rises, allowing stronger defenders. |
| `townMapMilMin` | 0.85 | Town defenders are stronger when faction militarization is low. |
| `townMapMilMax` | 1.15 | Strongly militarized towns can defend more strongly. |
| `townMapWarFactor` | 1.1 | Defenders are stronger while their faction is at war. |
| `townMapMaxPoints` | 3200 | Very large town defences can be raised to a higher cap. |
| `townMapMaxLoot` | 3000 | Raiders can find more valuable loot in a town map. |
| `townFamineFoodFactor` | 0.3 | The famine food-stock cut is milder. |
| `townMinStockScale` | 0.05 | Stockpiles are thinned less; the minimum remaining share rises. |
| `townStockNormal` | 1.3 | Thinning is stronger at a given stock-to-target ratio (it is the denominator). |
| `townMalnutritionMax` | 0.25 | Famine defenders can start with more severe malnutrition. |
| `v8LostThreshold` | 0.3 | A town needs to lose more defenders before the raid leaves a scar, costs prosperity and is recorded. |
| `v8ProsperityHit` | 0.05 | A qualifying raid costs the town more prosperity. |
| `friendsPerFigure` | 0.12 | Each freed captive keeps more of the town's defence away from the gate. |
| `friendsMaxShare` | 0.25 | The total defence reduction from freed captives is larger. |
| `smallRaidMaxPoints` | 300 | More forces march as raiding parties below this point bar; 0 or less disables it. |
| `smallRaidMaxFighters` | 3 | More forces march as raiding parties below this fighter bar; 0 or less disables it. |
| `warlordMinFighters` | 5 | A larger band is needed before a warlord can crown or ride. |
| `warlordMinPoints` | 500 | A larger raid is needed before a warlord can lead it. |
| `siegeMinTier` | 1 | Bands storm more towns at once instead of camping first. The tiers are hamlet 0, village 1, town 2, city 3. At 2, bands storm villages at once and still besiege towns and cities, but for less time. |
| `siegeBaseHours` | 24 | A camp at the lowest eligible tier lasts longer before storming. |
| `siegeHoursPerTier` | 12 | Higher-tier towns give a camp a longer window before storming. |
| `siegeFoodDrainPerDay` | 0.25 | Each camped band eats more of the town's food each day. |
| `siegeMaxWaitHours` | 120 | A band waits longer on a town with a map before giving up. |
| `siegeBrokenShare` | 0.6 | Sieges are easier to break. At 0.8, a band that started at 100 breaks below 80 instead of 60. `siegeBrokenMin` still applies. |
| `siegeBrokenMin` | 30 | Small camps break sooner: a band below this strength always gives up the siege. |
| `siegeReliefGoodwill` | 12 | Breaking a siege gives more goodwill. |
| `aidShare` | 0.75 | A town can send a larger share of its garrison as military aid. |
| `aidReserve` | 0.3 | More of the target garrison is kept home, reducing the levy. |
| `aidMinPoints` | 100 | A town needs more points before it can answer. |
| `aidReachFoot` | 10 | Military aid reaches farther for factions travelling on foot. |
| `aidReachAir` | 40 | Military aid reaches farther for factions travelling otherwise. |
| `aidLevyUnrest` | 0.2 | A held town gains more unrest per share of its garrison taken. |
| `banditSpawnChanceNear` | 0.10 | A pirate town with surplus near a colony is more likely to launch a camp each day. |
| `banditSpawnChanceFar` | 0.003 | A pirate town far from a colony is more likely to launch a camp each day. |
| `banditNearRadius` | 40 | More pirate towns count as near a colony, so near-camp rules apply over a larger area. |
| `banditMaxCamps` | 2 | More camps can be near the colony. |
| `banditMaxWorld` | 6 | More camps can exist world-wide. |
| `banditStrengthMin` | 60 | Pirate bands are stronger when launched from small garrisons, and fewer roam afterwards. |
| `banditStrengthMax` | 160 | Pirate bands can be stronger before the garrison cap limits them. |
| `banditCampDaysMin` | 6 | Camps last longer, so merchants are stopped for more days. |
| `banditCampDaysMax` | 10 | Camps can last longer before merchants are released. |
| `banditTollShare` | 0.08 | Camps ask a larger part of what a caravan carries. |
| `banditTollMin` | 50 | The smallest toll is higher, and caravans carrying less than this pass free. |
| `banditTollBase` | 100 | The highest toll of any camp is higher. |
| `banditTollPerStrength` | 4 | The highest toll grows faster with the camp's strength. |
| `banditTollGoodsFactor` | 1.25 | Camps take more in goods for the silver a caravan lacks. |
| `banditTollPointsPerFighter` | 30 | Fewer fighters are enough to pass a camp free. |

## Trade

| field | default | what a player notices when it goes up |
|---|---|---|
| `commodity.productionPerCapita` | Food 1.1; Medicine 0.037; Textiles 0.1187; Materials 0.2374; Components 0.0336; Weapons 0.0493; Apparel 0.084; Drugs 0.0302; Luxuries 0.0302; Animals 0.0336 | Base daily output per person rises before tech, land and crowding modifiers. |
| `commodity.consumptionPerCapita` | Food 1.0; Medicine 0.03; Textiles 0.1; Materials 0.2; Components 0.03; Weapons 0.04; Apparel 0.07; Drugs 0.025; Luxuries 0.025; Animals 0.03 | Base daily use per person rises before its tech curve and war multiplier. |
| `commodity.productionByTech` | Food (2,1), (3,1.05), (4,1.2), (5,1.35); Medicine (2,0.7), (3,0.85), (4,1.2), (5,1.5); Materials (2,0.8), (4,1.2), (5,1.4); Components (2,0), (3,0.15), (4,1), (5,1.6); others null (multiplier 1) | Higher curve points raise output at that tech level. |
| `commodity.consumptionByTech` | Medicine (2,0.6), (3,0.8), (4,1.1), (5,1.3); Materials (2,0.7), (4,1.2), (5,1.4); Components (2,0.05), (3,0.25), (4,1), (5,1.5); Luxuries (2,0.5), (4,1.2), (5,1.6); others null (multiplier 1) | Higher curve points raise use at that tech level. |
| `commodity.fertilityWeight` | Food 0.8; Medicine 0.3; Textiles 0.3; Materials 0.3; Drugs 0.6; others 0 | Output responds more strongly to fertile ground. |
| `commodity.wildlifeWeight` | Food 0.25; Textiles 0.5; Apparel 0.3; Animals 1.0; others 0 | Output responds more strongly to wildlife-rich ground. |
| `commodity.hillsWeight` | Materials 0.8; Components 0.3; Weapons 0.3; Luxuries 0.5; others 0 | Output responds more strongly to hilly ground. |
| `commodity.coastWeight` | Food 0.3; Luxuries 0.2; others 0 | Output responds more strongly to coastal ground. |
| `commodity.riverWeight` | Food 0.25; others 0 | Output responds more strongly to river-adjacent ground. |
| `commodity.crowdingSensitivity` | Food 0.8; Textiles 0.3; Materials 0.3; Drugs 0.3; Animals 0.5; others 0 | Output falls more steeply as the settlement fills its land. |
| `commodity.seasonality` | Food 0.45; Animals 0.3; others 0 | Output varies more with the growing season; the lean-season stock target also rises. |
| `commodity.targetStockDays` | Food 15; others 10 | The town wants more days of consumption in stock. |
| `commodity.maxStockDays` | Food 80; others 40 | The stock cap above which spoilage or waste pulls stock down rises. |
| `commodity.elasticity` | Food 0.7; others 0.5 | Supply, demand and stock-ratio exponents have a stronger effect on prices. |
| `commodity.warDemandFactor` | Medicine 1.4; Weapons 1.6; Apparel 1.15; others 1 | Consumption rises more while the owning faction is at war. |
| `commodity.silverPerUnit` | Food 20; Medicine 15; Textiles 15; Materials 10; Components 30; Weapons 40; Apparel 25; Drugs 12; Luxuries 30; Animals 40 | Each unit is worth more silver, so a fixed silver budget buys fewer units. |
| `taxPerCapitaPerDay` | 0.15 | Faction tax income and tribute due per inhabitant rise. |
| `minPriceFactor` | 0.5 | The lower price-factor clamp rises. |
| `maxPriceFactor` | 2.5 | The upper price-factor clamp rises, allowing higher prices. |
| `roadTrafficThreshold` | 500 | A pair needs more decayed traffic before it is road-worthy. |
| `roadTrafficDecayPerDay` | 0.98 | Recorded traffic decays more slowly (nearer 1 decays less). |
| `roadCheckDays` | 10 | Road checks and contract check ticks are spaced further apart. |
| `roadNpcMaxEdges` | 24 | NPC road routes can be longer. |
| `roadPlayerMaxEdges` | 30 | Player and contract routes can be longer. |
| `roadOpenPerFaction` | 2 | Each faction can have more open roads. |
| `roadOpenWorldwide` | 20 | The world-wide open-road cap rises. |
| `roadCostDirt` | 20 | The base silver cost of a dirt link rises before terrain scaling. |
| `roadCostStone` | 50 | The base silver cost of a stone link rises before terrain scaling. |
| `roadTerrainStep` | 0.25 | Each hill level above flat adds more to the terrain cost multiplier. |
| `roadTreasuryReserve` | 800 | More faction silver is left unspent, making fewer road projects affordable. |
| `roadWorkPerEdge` | 45000 | A caravan needs more work per link. |
| `roadStoneBlocksPerEdge` | 25 | A stone link needs more stone blocks. |
| `roadXpPerEdge` | 1000 | Each completed link awards more construction experience. |
| `roadContractPayFactor` | 1 | The computed contract payment rises. |
| `roadContractMinPay` | 100 | The minimum payment and its affordability check rise. |
| `roadContractRange` | 30 | Towns farther from your colony can offer a contract. The range stretches where towns are sparse. |
| `roadContractIntervalDays` | 30 | More days pass between two offers. |
| `roadContractDays` | 60 | You get more days to finish the road. |
| `roadContractReserve` | 800 | Fewer factions can afford to offer contracts. The reserve applies only when making the offer. At completion a faction with 80 silver left can pay all 80. |
| `roadContractFame` | 0.1 | Both towns gain more fame when a contract completes. |
| `roadContractGoodwill` | 6 | The faction's goodwill with the colony rises on completion. |
| `plannerTowns` | 40 | The route planner considers more nearest reachable towns that can trade. |
| `plannerMinSellFactor` | 1.25 | A “where to sell” row needs a higher sell-price-to-normal-price multiple. |
| `plannerMaxDays` | 20 | Routes with longer estimated travel are included. |
| `plannerMinProfit` | 1.10 | A route needs a higher estimated sell-price-to-buy-price multiple to be listed. |
| `traderRequestReach` | 30 | More same-faction towns can be offered in a trader request. |
| `traderRequestMaxTowns` | 6 | A trader request can offer more towns to choose from. |
| `questShortAt` | 1.15 | Towns need a higher price to count as short, so fewer shortage requests appear. |
| `questTownWeight` | 10 | Short towns carry more weight, so requests are more often aimed at them. |
| `questFame` | 0.1 | Each filled request gives the town more colony fame. |
| `trait.tradeVolume` | 1; F: Warlike 0.8, Mercantile 1.6, Isolationist 0.5, Marauders 0.3; R: Greedy 1.2, Paranoid 0.85 | Trade-deal chances and hired-band acceptance rise; the hire-price temper falls. |

## Towns

| field | default | what a player notices when it goes up |
|---|---|---|
| `baseGrowthPerDay` | 0.004 | Population grows faster when fed; overcrowded towns also decline faster. |
| `famineDeclinePerDay` | 0.06 | Hunger above the famine threshold causes faster population decline. |
| `minPopulation` | 8 | The lower population clamp used by seeding, capture and shocks rises. |
| `maxPopulation` | 1500 | The population capacity and upper clamp rise. |
| `prosperityDriftPerDay` | 0.03 | Prosperity moves faster towards its computed target. |
| `garrisonRegenPerDay` | 0.05 | Garrisons move faster towards their regrowth target, subject to the five-point floor. |
| `garrisonUpkeepPerPoint` | 0.02 | Faction upkeep per garrison point rises. |
| `townScarFullDays` | 10 | The last attack's scar stays at full severity longer. |
| `townScarFadeDays` | 60 | The scar fades to nothing over a longer period. |
| `tier.minPopulation` | Hamlet 0; Village 40; Town 150; City 450 | More population is needed to qualify for the tier. |
| `tier.garrisonPerCapita` | Hamlet 2.2; Village 2.0; Town 1.8; City 1.6 | The peace-time target garrison is larger per person. |
| `tier.tradeFactor` | Hamlet 0.6; Village 1.0; Town 1.4; City 2.0 | Merchant requests are more likely and caravan capacity is larger. |
| `tier.fortification` | Hamlet 1.0; Village 1.15; Town 1.4; City 1.8 | The defender term in battles is larger. |
| `tier.townMapRectScale` | Hamlet 0.7; Village 0.85; Town 1.0; City 1.3 | The town-map rectangle is larger (never below 20 cells). |
| `tier.townMapPointsFactor` | Hamlet 0.6; Village 0.8; Town 1.0; City 1.3 | Normal defenders on the town map have more raid points. |
| `tier.townMapLootFactor` | Hamlet 0.5; Village 0.8; Town 1.0; City 1.4 | Planned loot is worth more market value before the global cap. |
| `tier.townMapEdgeDefense` | Hamlet 0; Village -1; Town -1; City 4 | A wider edge defence is requested; -1 leaves vanilla's choice. |
| `trait.growth` | 1; F: Mercantile 1.1, Prolific 1.35, Zealous 1.1, Marauders 0.9; R: Generous 1.1, Builder 1.15 | The settlement population-growth term is multiplied higher. |

## People

| field | default | what a player notices when it goes up |
|---|---|---|
| `trait.commonality` | 1; F: Marauders 3 | That faction or ruler temperament is more likely to be drawn. |
| `faithStepDays` | 5 | Faith mixes are recomputed less often, so changes are slower. |
| `faithMaxPerTown` | 3 | More faiths can be retained in one town. |
| `faithMinShare` | 0.03 | More small faiths are hidden from the player's displays; this does not erase them. |
| `faithDropShare` | 0.001 | Faiths below a larger share are erased at a town's step. |
| `faithOwnerPull` | 0.015 | The owner's faith gains more of the remaining mix at each step. |
| `faithDiffuse` | 0.013 | Each differing neighbouring town carries more of its faith into the town. |
| `faithDiffuseRange` | 6 | The neighbour search radius expands (it is also used for peoples). |
| `faithDiffuseCap` | 0.01 | The total neighbour-diffusion cap per step rises. |
| `faithTrade` | 0.015 | Goods deliveries carry more of the seller's faith. |
| `faithTradeCap` | 0.01 | The total trade-carried faith cap between steps rises. |
| `faithConquest` | 0.1 | A captured town assigns more of its people to the conqueror's faith (doubled in a holy war). |
| `faithUnrest` | 0.15 | Rule by a foreign faith causes more unrest. |
| `faithUnrestMax` | 0.3 | The cap on faith-related unrest rises. |
| `faithMemeScale` | 0.002 | Faith-based goodwill drift per meme-compatibility point becomes stronger. |
| `minorAdoptShare` | 0.15 | A larger share of people is required before a foreign faith becomes a minor faith. |
| `minorDropShare` | 0.08 | An added minor faith is let go below a larger share. |
| `minorMax` | 2 | A faction can have more mod-added minor faiths. |
| `xenoStepDays` | 10 | Peoples mixes are recomputed less often, so changes are slower. |
| `xenoMaxPerTown` | 12 | More peoples can be retained in one town (clamped to 1–16). |
| `xenoMinShare` | 0.02 | More small peoples are hidden from the player's displays; this does not erase them. |
| `xenoDropShare` | 0.00001 | Peoples below a larger share are erased at a step or seeding, except the owner's own seed. |
| `xenoOwnerPull` | 0.01 | The mix blends more towards the owner's seed at each step. |
| `xenoDiffuse` | 0.002 | Each differing neighbouring town carries more of its peoples into the town. |
| `xenoDiffuseCap` | 0.002 | The total neighbour-diffusion cap per step rises. |
| `xenoTrade` | 0.003 | Goods deliveries carry a larger people blend. |
| `xenoTradeCap` | 0.01 | The total trade-carried people cap between steps rises. |
| `xenoConquest` | 0.08 | The conqueror's majority people gain a larger share on capture. |
| `xenoBorderBlend` | 0.15 | Foreign neighbours' peoples carry more weight in a new town's seed. |

## History

| field | default | what a player notices when it goes up |
|---|---|---|
| `chronicle.importance` | Minor unless the event XML sets Notable or Major | Higher importance gives the event more weight in news, letters and renown. |
| `maxMinorEntries` | 1500 | More minor chronicle entries are kept before pruning. |
| `digestMaxLines` | 6 | A chronicle digest can show more lines. |
| `maxMajorEntries` | 3000 | More Notable and Major entries are kept before pruning. |
| `newsProtectDays` | 60 | Newer chronicle entries are protected from pruning for longer. |
| `newsMajorWeight` | 2 | Major entries have more relevance in the news ranking. |
| `newsTouchFactor` | 2 | Entries touching the colony or a followed thing become more relevant. |
| `newsNearRange` | 20 | More events count as near the colony, so they rank higher. |
| `newsFarFloor` | 0.15 | Distant events keep more of their relevance. |
| `newsUnknownProximity` | 0.4 | Events with no known place become more relevant. |
| `followMax` | 24 | More things can be followed at once. |
| `followLettersPerDay` | 3 | More followed-news letters can be sent before the rest goes to the digest. |
| `regionNearDays` | 30 | The Region page's near list looks further back. |
| `regionMaxRows` | 15 | The Region page shows more near rows. |
| `regionMattersMax` | 20 | The Region page shows more open-matter rows (with a one-row minimum). |
| `rulerDeathAt55` | 0.01 | Rulers are more likely to die of age around 55. |
| `rulerDeathAt80` | 0.12 | Rulers are more likely to die of age around 80. |
| `rulerDeathMinAge` | 45 | Rulers do not die of age below a higher age. |
| `fallGraceFullYears` | 10 | Shorter histories get no last-town fall for longer. |
| `fallGraceMaxYears` | 10 | Long histories get more grace years before a last-town fall. |
| `fallGraceMinYears` | 5 | Long histories get a higher minimum grace before a last-town fall. |
| `minLivingFactions` | 4 | More last-town falls are refused while too few factions live. |
| `minLivingShare` | 0.6 | The share-based living-faction floor rises, so more last-town falls are refused. |
| `collapseTownShare` | 0.4 | More of a faction's peak towns must be lost before a collapse. |
| `collapseMinTowns` | 3 | A collapse needs a larger peak-town count. |
| `collapseWindowYears` | 5 | Town losses are measured over a longer window. |
| `collapseFamineShare` | 0.5 | A capital-fell collapse needs a larger famine share. |
| `darkAgeMinYears` | 15 | Dark ages can last longer at the lower end. |
| `darkAgeMaxYears` | 30 | Dark ages can last longer. |
| `darkAgeLearnFactor` | 0.3 | Learning is faster during a dark age (1 is normal speed). |
| `decayProsperity` | 0.25 | More years count as poor when prosperity is below this threshold. |
| `decayYears` | 5 | More consecutive poor years are needed before progress or an age is lost; 0 disables decay. |
| `eraHysteresisYears` | 10 | An era band must wait longer before it is considered settled. |
| `eraDarkDrop` | 0.4 | A larger mean know-how drop is needed for a world dark age. |
| `overstretchUnrest` | 0.15 | A town's unrest target rises more per fractional town above the expansion cap. |
| `maxLegendRecords` | 3000 | More legend records are kept before culling. |
| `legendWarYears` | 3 | A war needs to last longer before it earns a title milestone. |
