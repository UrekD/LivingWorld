# Living World

> **Proof of concept, work in progress. AI-generated.** The code, tests, icons and most of these docs were written by
> AI coding agents (Claude via Claude Code, with reviews by Claude and GPT models), directed by one person. It passes
> automated in-game tests in a headless harness, but it has had only one short play test, no long play on a real
> save, no line-by-line human review, and is not on the Steam Workshop. Use it on a copy of your save. How it was made and
> tested, and what was not tested: [docs/HOW-IT-WAS-MADE.md](docs/HOW-IT-WAS-MADE.md).
>
> Community-made mod. Not affiliated with or endorsed by Ludeon Studios. RimWorld is © Ludeon Studios.

RimWorld 1.7 mod (work in progress). The world beyond your colony is a living simulation in the spirit of Dwarf
Fortress. Factions, settlements and people keep living, trading, fighting and changing on their own. What the
storyteller sends you comes from that world, and what you do feeds back into it. Requires
[Harmony](https://github.com/pardeike/HarmonyRimWorld).

## Screenshots

Taken by the automated UI tour (`tools/uitour.sh`) on a test world after two years of generated history, in dev mode
(hence the dev buttons).

| | |
|---|---|
| ![Chronicle: News](docs/screenshots/chronicle-news.png) | ![Chronicle: Region](docs/screenshots/chronicle-region.png) |
| The Chronicle's news, ranked by how much it matters to you: wars, foundings, a warlord's death and the blood feud it started | Your region: open matters (war requests, aid, envoys, orders, hostages, contracts, feuds), followed towns and what happened near you |
| ![Chronicle: Factions](docs/screenshots/chronicle-factions.png) | ![Chronicle: Markets](docs/screenshots/chronicle-markets.png) |
| Factions with their age, temperament, ruler, goal, strength, treasury and borders (pin one to follow it) | What nearby towns pay for each kind of goods |
| ![Borders on the world map](docs/screenshots/world-borders.png) | ![War fronts overlay](docs/screenshots/world-war-fronts.png) |
| Borders: each town claims land by its size, roads join towns that trade | The war-fronts overlay: battles of the last 30 days and war bands on the march |
| ![A war band on the world map](docs/screenshots/world-warband.png) | ![Settlement tab](docs/screenshots/world-settlement-tab-arms.png) |
| A war band marching on an enemy town | A town's stores, prices and season, with the arms the colony sold it for its war |
| ![Diplomacy dialog](docs/screenshots/diplomacy-dialog.png) | ![A town held as a tributary](docs/screenshots/world-tributary.png) |
| Sending your own envoy: peace, a gift, or a blood price | A town the colony took and set free, paying tribute while its old master wants it back |
| ![Road contract offer](docs/screenshots/world-road-contract.png) | ![Friends inside the walls](docs/screenshots/world-friends-inside.png) |
| Two towns that trade but cannot afford a road pay the colony to build it | A captive you once freed thins the defence of their home town before your assault |
| ![Attack the besiegers](docs/screenshots/world-siege.png) | ![A town's peoples and its siege](docs/screenshots/world-town-peoples-siege.png) |
| A caravan next to a war band camped before a friendly town can attack it | A besieged town: when the band storms, its faith and the peoples (xenotypes) living there |
| ![Military aid from a real town](docs/screenshots/aid-call.png) | ![Request a trader from a town](docs/screenshots/request-trader.png) |
| Calling an ally for help: the fighters come from one of its towns, as many as that town can spare | Requesting a trader: pick the town, and its caravan walks from there with that town's goods |
| ![Ordering goods from a merchant](docs/screenshots/purchase-order.png) | ![A hostage offer](docs/screenshots/hostage-letter.png) |
| A merchant you know takes an order for goods their town has to spare, delivered on a later visit | A captured warlord shields their town from raids; their people offer silver, or peace for their return |
| ![Handing over a commission](docs/screenshots/commission-handover.png) | |
| Delivering a merchant's commission yourself, at their town |  |

## What it does

**A world that lives**
- Every NPC settlement has a population, prosperity, a garrison, unrest and stocks of ten commodity kinds (food,
  medicine, textiles, materials, components, weapons, apparel, drugs, luxuries, animals). They are produced from the
  land and the faction's tech level, and consumed by the people.
- Food follows the seasons: towns harvest in summer and live off their stores in winter, so prices and shortages
  have a yearly rhythm (longer winters, bigger stores).
- Settlements grow into villages, towns and cities, or starve and shrink. They have a specialty ("mining town",
  "farming village") and suffer plague and blight, or hold great fairs.
- Factions have temperaments (warlike, mercantile, expansionist, honorable, treacherous, …), a treasury, war
  weariness and grudges.
- **An age of change:** factions learn. A tribe that prospers and trades with advanced neighbours reaches the
  medieval age, then the industrial; outlanders become spacers. Their economy grows, they fight harder, and their
  raiders bring better weapons. When a big faction enters a new age, its most traditional town may break away and
  keep the old ways. If wars (or you) wipe peoples out, or no tribes or no advanced peoples are left, new peoples
  arrive from beyond the known lands and settle empty land.
- **Rulers matter:** each ruler has a temperament of their own (ambitious, cautious, cruel, just, builder, …) and a
  goal: conquer a weaker enemy, avenge a grudge (perhaps against you), make their people rich, found new towns.
  Goals steer wars, peace and expansion, and succeed or are given up in the chronicle. A disputed succession can
  split a large faction.
- Diplomacy runs on vanilla goodwill, so pawns on maps agree with the world. Neighbours drift apart, trade partners
  grow closer, wars are declared for reasons, allies join in, envoys carry peace offers and alliances.
- **Wars:** war bands march on enemy settlements and plunder, conquer or (rarely) raze them. Factions can be wiped
  out. Occupied towns resent their masters and may rise up. Big factions can split, and rebels found a new faction.
- **Fight in their wars:** you hear when a war band marches on a friendly or followed town near you. Before it storms a
  village or bigger it camps outside the walls for a day or more while the town's food runs down. A caravan next to
  the camp can *Attack the besiegers*: break the band and the town's people remember it (goodwill, fame, a deed, the
  war swings their way); fall back and the siege goes on with whoever is left.
- **Expansion:** settlers found new towns and rebuild ruins, on free land or their own faction's, never close to
  your colony.
- **History before you land:** a new world first lives through some years (setting, default 2). It starts with wars,
  ruins, new towns and a chronicle reaching back.

**Land and roads**
- **Borders:** each town claims the land within a few days' walk; bigger towns and capitals reach further, and your
  colony's reach grows with its renown. Each tile belongs to the nearest claim. Factions whose lands touch grow
  rivalrous.
- **Roads:** towns that trade a lot build roads between them, paid from the treasury. Tribes build dirt roads, others
  stone. Roads decay when trade stops or the towns fall out. Your caravans can build roads too: *Build road…* on a
  caravan, then pick a tile up to 30 tiles away. A dirt road is work only; a stone road also needs 25 stone blocks
  per tile. In vanilla every road is equally fast, so the stone road is only for looks. A town joined to your colony
  by road sends merchants and visitors more often and thinks better of you. Two busy towns near your colony that cannot
  build their road themselves may offer your colony silver to build it (a letter; one offer at a time, by drop pod when done).
- **Town maps follow the world:** when you attack a town, a city has bigger grounds than a hamlet, and the defenders
  follow its garrison. Loot follows its wealth, and stockpiles are thin when its stores are low. A recent sack leaves
  damage, rubble and ash, and starving defenders are underfed. The inspect pane says how strongly it would defend.
- **Friends inside the walls:** a captive you once set free who lives in a town you assault gets word out: the town
  defends with fewer people (12% per friend, at most 25%), a letter names them, and the inspect pane lists them.
  Colonists with family or roots in a town your colony attacks take it badly.

**You can see it happen**
- Parties travel on the world map: merchants carrying goods between towns, war bands, envoys, settlers, travellers.
  Select one to see where it goes, what it carries and when it arrives.
- The **Chronicle** tab (book button) has the following pages:
  - *News:* the world's history, with dates, filters and jump-to.
  - *Factions:* traits, leader, strength, treasury, enemies.
  - *Wars:* causes, battles and who is winning.
  - *Settlements:* sortable table.
  - *Markets:* what nearby towns pay for each good, and *Routes*: where a good sells well, and buy-here, sell-there
    runs from your colony with estimated profit and travel days.
  - *People:* notable figures.
- **World map overlays:** a button among the world view's bottom-right icons picks one overlay:
  - *Borders:* faction territory.
  - *War fronts:* the borders between factions at war, the last 30 days' battles, and lines from war bands to their
    targets.
  - *Trade:* the busiest routes and merchants on the road.
  - *Prosperity:* each town's land, from destitute to thriving, with famine marked.
  - *Shortage:* overall, or of one good.

  A legend at the top explains the colours. The same choice is in the mod settings.
- World news comes as a periodic digest letter. Events that involve you get their own letter.

**The storyteller's events come from the world**
- When the storyteller sends a raid, a war band sets out from a real hostile settlement. You get a warning with its
  origin and ETA, and can watch it march. Meet it with a caravan and you fight it on the road; beat it there and it
  never reaches your colony.
- Trade caravans and visitors also walk in from real towns. Afterwards they go home with what they earned, and
  raiders go home with their survivors. Losses weaken their home town.
- **Military aid comes from a real town.** An ally answers the comms console (and the storyteller's unrequested
  reinforcements) from one of its towns within reach, with at most three quarters of that town's garrison and never its
  last defenders, never more than before. The town is weaker until its fighters come home, and its dead stay dead. A
  **nerf** to aid from held towns and small allies, a **buff** to tribal allies, who now come on foot when they are
  close. A held town's levy raises its unrest. *Request trader* lets you pick the town; its caravan walks from there.
- **Recurring people:** the merchant who traded with you comes back with the next caravan from that town, and the
  warlord who raided you leads the next war band in person. Kill a warlord and their town is weakened and swears
  revenge.
- **Markets:** trade prices follow the trader's home market. A starving town pays far more for food, and a town at
  war pays more for weapons. The price tooltip tells you why. Your trades move that market.
- **Arms to the front:** weapons (and, at half weight, medicine) you sell to a town at war make its defence up to 20%
  stronger for a while; the settlement tab shows the supply. The buyer's enemies hold it against you (a grudge, a
  little goodwill), and the price tooltip warns you before you sell.
- **Aid requests:** a nearby town in famine or shortage sends a messenger. Help it in time and you earn goodwill and
  fame there.
- **Fame:** treat a town's visitors well and your name is good there, which means better prices. Friendly towns
  nearby where you are well known send merchants and visitors of their own accord.
- **Colonists have roots:** a recruit remembers their home town and is shaken when it is razed, conquered or
  plundered, and glad when you help it. Colonists talk about the wars, prices, famines and their home towns.
- Merchants on the road stop to trade with your caravans.
- **Requests and demands:**
  - An ally at war asks you to destroy an enemy town, for silver and friendship.
  - A strong, warlike neighbour demands tribute. Pay and its raids go elsewhere for a season; refuse and it marches.
  - Refugees from a nearby razed or starving town ask to lodge with you.
- **Your own diplomacy:** the *Diplomacy* button on the Chronicle's Factions page sends an envoy walking to a
  faction's nearest town. The envoy can offer peace to an enemy (a gift helps; treacherous hosts may keep it and
  the envoy), call an ally to march against one of your enemies, or demand tribute from a weaker neighbour. The
  dialog shows each offer's chance of acceptance, and the envoy comes back with the answer. It can also hire a war
  band (below).
- **Yearly fairs:** prosperous towns hold a week-long fair at a fixed time in their warm season. You hear of it a
  few days ahead, friendly colonies nearby are invited, the market restocks, and trading there gets better prices.
- **Visitors bring their world with them:** people from a sacked, starving or warring town are shaken (and the
  hungry eat first), people from a fair are cheerful, and they tell your colonists about it. Old acquaintances
  greet each other, and at high goodwill a ruler may come along in person with a proposal: a trade pact, a war to
  join, leave to found a town near you, or a gift.
- **Prisoners have a home:** a captured raider is from a real town. Their faction may offer a ransom; set them
  free and that town remembers it kindly, let them die in your cells and it holds a grudge. Their next visitors
  say so to your colonists, and a captive you freed may come back one day with a gift, looking for the colonists
  who were kind to them.
- **Hostages:** a warlord, a ruler or a ruler's close kin in your cells is a hostage, one per faction. While you hold
  them their town's war bands come from the faction's other towns instead (never fewer raids), and while their people
  are at war with you they renew the ransom offer, a little higher each time, with "peace for their return" beside
  it. Hold them past a month and their town sends a rescue band, which may spark a prison break when it arrives
  (setting *Hostages*). Fixes that came with it, for every prisoner: one who walks off the map is an escape, not a
  release; a prisoner you sell or who is kidnapped is gone (the town's warlord can be replaced), not stuck alive; a
  captive's figure is no longer pruned while you hold them; and peace made through an envoy now also calls off a
  revenge raid already queued with the storyteller.
- **Family in the world:** someone who joins you from a real town may leave a parent there. The parent may come with
  that town's visitors to see them, and if the town is razed your colonist may lose them.
- **Commissions:** a merchant who knows you may order goods their town is short of (medicine, cloth, components,
  …) for their next visit, at a better price. Deliver and the town's shortage eases and your name rises there.
- **Orders from merchants:** while a merchant who knows you stands in your colony, you can ask them to bring cloth,
  components or medicine from their town's spare stores on a later visit. You pay when they arrive, a little more than a
  trader would ask. The goods are set aside in the town's stores meanwhile; nobody can say when the merchant returns, and
  the order lapses after 60 days (setting: *Orders from visiting merchants*).
- **Handovers at a town:** an accepted order can also be carried to the merchant's town by a caravan and paid there.
  Vanilla's special trade requests come mostly from nearby towns that are short of something, and ask for it (within
  the usual value). Filling one, or an order, puts the goods into that town's stores and raises your name there.
  *Trade requests read the world* in the settings switches the request part off.
- **Visitors ask for help:** people from a starving town ask to buy meals; someone from a sacked town asks to stay;
  visitors from a town at war may hire your best spare fighter. The colonist travels there, fights for a few days and
  walks back in, usually with pay and plunder, sometimes wounded, rarely not at all. Someone grown always stays home.
  While away they are not on the colonist bar; their party is on the world map.
- **Raiders' morale follows the world:** war-weary raiders or men whose home town fell break sooner; a ruler's
  sworn vengeance makes them hold on.
- **Your deeds are remembered:** destroy a settlement and it goes into the chronicle. Its colonists grieve, and its
  faction swears revenge. Visitors bring news from their region.
- **Blood feuds:** kill a warlord and their child (or a sworn comrade) may swear to kill the colonist who did it. The
  avenger takes over that town's war bands, comes for the slayer, and returns while the feud stays open. Kill or
  capture them to end it, or send an envoy with a blood price. The hunted colonist feels it until it's over.
- **Careers:** a merchant who keeps coming becomes a merchant prince with a heavier purse, and a warlord who keeps
  raiding becomes a dread warlord with bigger war bands. Old ones retire, and their grown child takes over.
- **Ruling houses:** each faction is ruled by a house. Usually an heir carries the name on ("of House Vane, 3rd of the
  line"). Sometimes a rival house seizes the rule, and a big faction may split over it, with the deposed house leading
  the breakaway.
- **Rulers can fall:** when a faction's capital is taken, its ruler may die there, and a successor takes over.
- **Legends:** the Chronicle's *Legends* page shows your colony's renown and each colonist's deeds (a warlord slain,
  a fight abroad, a refugee taken in), the dead too. *Export legends* writes the world's history to
  `<save data folder>/LivingWorld/Legends/` as a web page and a plain-text file: factions, wars, settlements,
  figures, your deeds and the chronicle year by year.
- Each settlement has a *Living world* inspect tab on the world map: people, market, notable people and history. The
  Chronicle also has a *Relations* matrix.

**Your own conquests and hires**
- **Hold a conquered town:** when your colonists beat the defenders of a hostile town, a dialog lets you *Hold* it or
  *Raze* it. A held town becomes a free town once your people leave its map, with its own faction ("Free town of …")
  allied to you. Its old masters go to war to win it back, and their enemies think better of you. You can hold up to
  six towns.
- **Tribute and loyalty:** a held town pays tribute every 15 days: silver, plus goods from its surplus, carried by a
  convoy on the world map (or by drop pod if the convoy can't reach you). You set the rate (suspended, light, normal
  or heavy) with the town's *Tribute* button, once every 15 days. A heavier rate brings in more and stirs more
  unrest. *Send a gift* calms it, and a road to your colony helps a little. A restless town warns you; past that it
  may rise, going back to its old masters or breaking free. *Release town* lets it go on good terms.
- **Hire a war band:** pay a faction that is not hostile to you, and is already at war with one of your enemies, to
  send a war band against one of that enemy's towns. Use *Hire a war band* on the town, or the Diplomacy dialog. An
  envoy carries the silver; the price follows the band's strength, and you see the odds and the ETA first. If they
  refuse, the silver comes home. If the band is called off before it fights, half comes back. A town the band takes
  goes to the faction you hired, not to you.

## Reporting lag

Mod settings → Living World → *Performance log* writes one line per in-game day to
`<save data folder>/LivingWorld/perf-<date>.csv` (real seconds per day, tick and frame cost, time spent in Living World,
all map components, Spaceports and Hospitality). Send that file along with a lag report.

## Compatibility

- **Hospitality (Continued)** (`Orion.Hospitality`): guests come from real towns as world parties. How they were
  treated feeds into your fame there.
- **Rimsential Spaceports (Continued)** (`zal.spaceports`): with a spaceport, spacefaring visitors and traders fly in
  instead of walking. Upstream Spaceports has no 1.7 build yet; `tools/compat/build-spaceports-1.7.sh` builds one from
  its source. Details: [docs/compat-hospitality-spaceports.md](docs/compat-hospitality-spaceports.md).
- **Vanilla Outposts Expanded** (`vanillaexpanded.outposts`): compatible; outposts keep their tile on the border map, NPC
  towns are never founded on or next to them. Outpost occupants don't count toward the colony's strength.
- **Vanilla Base Generation Expanded, VFE Medieval 2 / Classical** (KCSG towns): town maps follow the town's strength,
  starve, carry scars and remember your raid. The layout keeps its own size and walls, and has no separate loot pile.
- **VFE Settlers** (its civil settlers): their towns keep Settlers' own layout and defenders; a raid there still costs the
  town.
- **Geological Landforms:** a landform that keeps traders or visitors out keeps Living World's traders, visitors and
  commissioned merchants out too.
- **Vehicle Framework / Vanilla Vehicles Expanded:** vehicle caravans can trade with merchants on the road, be
  intercepted and attack besiegers, but can't build roads (form a caravan on foot for that).
- **Humanoid Alien Races:** raiders' upgraded weapons and town defenders' xenotypes respect race restrictions.
- **VFE Classical republics and other one-name factions:** a second faction of the kind gets a numbered name.
- Tested together (smoke, no errors from Living World; the two known upstream errors are listed in docs/compat-hospitality-spaceports.md): VEF, VFE Empire/Tribals/Pirates/Deserters, VTE, VEE, VRE Saurid/Hussar, Smarter
  Visitors, World Tech Level, Roads of the Rim, Map Preview.
- Other mods that replace the vanilla raid, trader or visitor incident workers: Living World detects them, keeps
  their behaviour and only skips the "travel on the world map" part.
- Odyssey: only surface settlements take part. Colonies off the surface get vanilla arrivals.
- Every subsystem can be switched off in the mod settings. To remove the mod from a running save, use *Prepare this save
  for removing the mod* in the settings, then save. This switches the simulation off for that save only.

## Building

The build compiles against the game's own DLLs, so you need a RimWorld 1.7 Windows install. The Makefile and the
csproj look for `Assembly-CSharp.dll` in the repo folder or any folder above it, and in a `RimWorld/` subfolder of each
of those (for example `~/RimWorld` next to `~/rim-mods/living-world`). Anywhere else, set `RIMWORLD_DIR=/path/to/RimWorld`.

Requirements: .NET SDK 10 (the mod targets `net10.0`, like 1.7 itself), NuGet access for `Lib.Harmony` 3.0.0-rc.3, `make`.

| Target | What it does |
|---|---|
| `make build` | builds the mod into `Mods/LivingWorld/Assemblies/` |
| `make lint` | build + offline check of every XML def field and reference against the game's types |
| `make test DAYS=n PLAN=p` | lint + in-game autotest under the headless harness (see below) |
| `make link` | symlinks `Mods/LivingWorld` into the game's `Mods/` folder so the game loads this checkout |
| `make dist` | writes `dist/LivingWorld/` and `dist/LivingWorld.zip` (override with `DIST_DIR=`) |
| `make clean` | removes build output |

## Testing

`tools/autotest.sh [days] [plan]` starts a quick game with a fixed seed. It runs the given days as fast as possible,
saves and reloads halfway, checks invariants and prints `[LivingWorld:test] PASS|FAIL`. Plans:

| Plan | What it exercises |
|---|---|
| `normal` | storyteller raid, trade caravan and visitors as world parties, market probe, recurring figures, roads (caravan-built and NPC), world overlays, trade-route planner, save/load |
| `history` | 10 years of pre-landing history with yearly balance lines |
| `hospitality` | the same with Hospitality |
| `spaceports` | a built spaceport with Spaceports + Hospitality: shuttles land |
| `compat` | the mods that overlap most, by group: faction names, the adapters, landform and vehicle caravans, HAR restrictions, the upstream-error filters (each group runs only when its mod is active) |
| `outposts` | Vanilla Outposts Expanded: no town is founded on or next to an outpost, outposts keep their tile in the territory and survive save/load, raids unaffected |
| `roadtrade` | a player caravan trades with merchants on the road |
| `intercept` | a player caravan meets a war band (encounter maps need a windowed run: `RW_WINDOWED=1`) |
| `refugees` | a nearby disaster sends refugees (vanilla lodger quest, Royalty) |
| `demands` | tribute: refusing or ignoring it starts a vendetta, paying uses silver on the map and keeps that faction's raids away; war request rewards; per-save removal switch |
| `prisoners` | captives (ransom, death in captivity, release), visitors' pleas, mercenary contracts, kin, blood feuds (sworn, hunted, ended, avenged, blood price, warnings), careers (merchant princes, dread warlords, retirement) and hostages (the shield, renewing offers, peace for a return, rescue and breakout, escape, sale, kidnap, save/load) |
| `ages` | raider weapons of a faction's learned age, a faction advancing and its old ways splitting off, a new people arriving, a deposed house leading a breakaway |
| `diplomacy` | the colony's envoys: peace, tribute, call to arms (forced answers), and one envoy walking there and back; ruling houses; hiring a war band |
| `life` | a month on Peaceful with nothing forced (colonists kept fed): what visits, orders and pleas happen on their own |
| `townmaps` | real maps of one town in several states: size by tier, defenders, loot, sacked and starving, a faded scar |
| `agency` | holding conquered towns: the hold or raze choice, handover, tribute payments and rates, gifts, unrest, revolt, release, save/load |
| `agencycore` | the same with Core only, no expansions |
| `agencyremoval` | saves with a held town prepared for removal (used by `tools/removal-check.sh`) |
| `faithsremoval` | saves with a faction holding a minor faith the mod added, prepared for removal or not, and the same world before the adoption (used by `tools/removal-check.sh`; Ideology) |
| `ambush` | a vanilla caravan ambush still makes its map |
| `load` | continues the last autotest save in a fresh process |
| `stress` | full planet (about 900 settlements): performance per in-game day |
| `uitour` | `tools/uitour.sh`: windowed run with a screenshot of every page |

`tools/regression.sh` runs the main plans in parallel on the native Linux build. Every game takes one of five
machine-wide slots (`tools/rw-slot.sh`) and waits for free memory, so runs from several repositories share the machine.
It also runs the removal check (`tools/removal-check.sh`): saves with and without a held town, prepared for removal,
are loaded in a game without Living World.

`tools/history-golden.sh determinism|record|compare <suffix>` checks that history is deterministic: the same seed and
build must give the same daily history lines and state checksums. `determinism` runs twice and compares the runs,
`record` writes a golden file, and `compare` diffs a run against the golden, optionally with some settings switched
off (a feature that is off, or whose expansion is absent, must not change history). `tools/make-savedata.sh <suffix>
[DLCs…]` writes a save-data folder's `ModsConfig.xml` for a set of expansions; `--all` makes the standard set
(`-nodlc`, `-ideo`, `-bio`, `-roy`, `-ano`, `-ideobio`).

The games run under the headless harness of [ColonyScale](https://github.com/UrekD/ColonyScale)
(`tools/headless/run-game.sh`: offline, Xvfb, the Windows build under portable Wine or the native Linux build). Check
it out next to this repo as `colony-scale`, or point `RW_RUNNER` at its `run-game.sh`. `RW_GAME_DIR=/path/to/RimWorld`
picks the install to run (for example a native Linux build). The tests need a save-data folder with a
`Config/ModsConfig.xml` enabling Harmony, Core, the expansions and `urekd.livingworld` in `.work/savedata/`.

## Sources and credits

Used to build, run or test the mod:

- **[RimWorld](https://rimworldgame.com/)** by Ludeon Studios. The mod compiles against the game's DLLs, and vanilla
  methods were read in decompiled form for reference. That is allowed by the [RimWorld EULA](https://rimworldgame.com/eula/),
  which says mods must be free and must be presented as community-made. No game files or decompiled sources are in
  this repository.
- **[Harmony](https://github.com/pardeike/Harmony)** by Andreas Pardeike (MIT): the patching library (`Lib.Harmony`
  NuGet, compile-time only). At runtime it comes from the **[Harmony mod](https://github.com/pardeike/HarmonyRimWorld)**
  (`brrainz.harmony`, MIT).
- **[ColonyScale](https://github.com/UrekD/ColonyScale)** (Unlicense): the headless test harness. It uses
  **[Wine](https://www.winehq.org/)** (LGPL-2.1+) in the portable builds by
  **[Kron4ek/Wine-Builds](https://github.com/Kron4ek/Wine-Builds)**, **Xvfb** (X.Org) and Mesa's lavapipe for the
  windowed screenshot runs.
- **[ILSpy / ilspycmd](https://github.com/icsharpcode/ILSpy)** (MIT): decompiling the game for reference.
- **.NET SDK** (Microsoft, MIT).

Integrations (no code copied; built from their source only to test against them, not distributed here):

- **[Hospitality (Continued)](https://github.com/Zaljerem/Hospitality)** by Orion, continued by Zaljerem (GPL-3).
  Living World calls it only through reflection at runtime.
- **[Rimsential Spaceports (Continued)](https://github.com/Zaljerem/RimsentialSpaceportsContinued)** by Zaljerem
  (MIT). `tools/compat/` holds our own project file and script that build it for 1.7 from a checkout of its source.
- **[Space Services](https://github.com/jdubarb/spaceservices)** by jdubarb (GPL-3.0): its source was read while
  working out which mod "space visitors" meant. Not integrated.

Inspiration (ideas only; their code was not used):

- **Dwarf Fortress** by Bay 12 Games: the idea of a world with its own history that keeps going around the player.
- **[RimWar](https://github.com/TorannD/RimWar)** by TorannD (MIT), **[World Domination](https://steamcommunity.com/sharedfiles/filedetails/?id=3646291383)**,
  **Dynamic Diplomacy** and **More Faction Interaction**: earlier RimWorld mods with world-map war bands, NPC wars and
  diplomacy. They were studied from their public descriptions and player feedback to decide what to do differently
  (for example, routing the storyteller's own incidents through the world instead of adding a second stream of
  events).

AI tools used to write the code are listed in [docs/HOW-IT-WAS-MADE.md](docs/HOW-IT-WAS-MADE.md).

## License

[PolyForm Noncommercial 1.0.0](LICENSE): free to use, modify and share for any noncommercial purpose; commercial use is
not allowed. Copies must keep the license and its `Required Notice` line, which credits UrekD. No warranty. This covers
the code in this repository only, not RimWorld or the third-party projects above.
