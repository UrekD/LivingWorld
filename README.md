# Living World

![Steam Downloads](https://img.shields.io/steam/downloads/3846875441)
![Steam Subscriptions](https://img.shields.io/steam/subscriptions/3846875441)
![Steam Favorites](https://img.shields.io/steam/favorites/3846875441)


**[Subscribe on the Steam Workshop](https://steamcommunity.com/sharedfiles/filedetails/?id=3846875441)**

A town can survive a plague and still fall to the next war band. Its merchants may have sold you medicine last summer. This winter, the people at your gate may be asking for shelter.

Living World gives RimWorld's factions towns that grow, trade, go hungry and fight over land. Rulers die and their heirs inherit old feuds. Your storyteller still sends raids. You may see the raiders leave home, meet them on the road and later ransom a prisoner back to that same town.

**[Play your first year](docs/guide/first-year.md)** · [Guide](docs/guide/README.md) · [FAQ](docs/FAQ.md) · [Compatibility](#compatibility) · [Safe removal](#upgrading-or-removing-the-mod) · [Roadmap](docs/ROADMAP.md)

For **RimWorld 1.7**, single player. Load [Harmony](https://github.com/pardeike/HarmonyRimWorld) first. All DLCs are optional. [Install or add to a save](docs/FAQ.md#installing) · [Compare world mods](docs/FAQ.md#how-is-this-different-from-world-domination-20-rim-war-and-hegemony) · [Performance](docs/FAQ.md#how-much-does-it-cost).

> **Use a copy of your save.** This mod is made with AI. One person directs development and plays. Most [testing](docs/HOW-IT-WAS-MADE.md) is automated.
>
> Community-made mod. Not affiliated with or endorsed by Ludeon Studios. RimWorld is © Ludeon Studios.

<a name="whats-new-in-022"></a>

## What's new in 0.22.1

0.22.1 is 0.22 with [small repairs](CHANGELOG.md#0221---2027-01-02). New since 0.21:

- **[Why?](docs/guide/history.md#why)** shows what led to a war, a ruler's goal or a raid. [Take a side](docs/guide/wars.md#choosing-a-side-in-a-war) in a new war and the other side shuts you out of its markets.
- [Released prisoners and former colonists](docs/guide/history.md#people-from-a-town) can walk home. Even after your last colony falls, [neighbours remember it](docs/guide/history.md#when-your-colony-ends).
- A fighter's [weapon, skill, armour and health](docs/guide/history.md#sending-a-colonist-away) now decide how their contract ends. The letter shows the chances.
- With Biotech, [polluted land can recover](docs/guide/settings.md#expansions). With Mercenaries For Me, hired squads sent against you can march from the town that hired them.

**Updating a save?** [Read this before you unpause](docs/FAQ.md#are-my-old-saves-compatible-after-an-update).

<a name="whats-new-in-021"></a>
<a name="what-came-with-020"></a>
<a name="what-came-with-019"></a>

[Full changelog](CHANGELOG.md) · [0.22.0](CHANGELOG.md#0220---2027-01-02) · [0.21](CHANGELOG.md#0210---2026-12-31) · [0.20](CHANGELOG.md#0200) · [0.19](CHANGELOG.md#0190---2026-12-29)

## What it does

Open the quill on the bottom bar for the **Chronicle**. Start with **Region** for nearby news and deadlines. From there, pick something to follow.

| If you want to… | Where to look |
|---|---|
| Find a buyer for your harvest | [Markets → Routes](docs/guide/trade.md#the-markets-page) estimates prices and travel time. A fair can turn a long trip into a good deal. |
| See who's coming | The [movement overlay](docs/guide/movement.md) lists parties and known destinations. The [picture key](docs/FAQ.md#what-do-the-world-map-icons-mean) shows which war bands have a leader. |
| Make friends | [Factions](docs/guide/rulers.md#the-factions-page) shows rulers, goals and grudges. Send an envoy, teach abroad or host an heir. |
| Help a neighbour | [Wars](docs/guide/wars.md) tracks campaigns. Break a siege, defend a town against animals or pay for a rising. |
| Find someone | [People](docs/guide/history.md#people-from-a-town) tracks familiar faces. [Kidnapped colonists](docs/guide/wars.md#kidnapped-colonists) appear under **Region → Open matters**. |
| Find out what happened here | Select a town and open [Town → Story](docs/guide/history.md#towns-and-places-remember-you). Explore a ruin or [export the world's history](docs/guide/history.md#export-legends). |

## Settings

Open **Mod settings → Living World**. Search by topic or open **Glossary** for the numbers. To keep the storyteller's raids and turn off new reprisals, rescues and tribute demands, set [Danger from the world](docs/guide/settings.md#scale) to *as vanilla*. For fewer letters, change [World news letters](docs/guide/settings.md#news). [All settings](docs/guide/settings.md) lists what each switch affects.

<a name="collection-settings"></a>

For [collection of the war dead](docs/guide/trade.md#couriers-returning-the-war-dead), enable *Notable people*, *Return the war dead* and *Parties on the world map*.

### Upgrading or removing the mod

**Back up first.** Updates preserve existing history. Check the [upgrade notes](docs/FAQ.md#are-my-old-saves-compatible-after-an-update) first. With Biotech, turn off [The land recovers](docs/guide/settings.md#pollution) before you load the save, or at least before you unpause, if you want to keep the pollution.

**Going back to an older version?** Load the save from before the update with the version that made it. A save made in 0.22 or 0.22.1 isn't safe in 0.21.

Disabling the mod without preparation can lose people, bodies and silver on the road.

1. Bring everyone home from [defending a town](docs/guide/wars.md#joining-the-defence). Disabling the mod with that map open can destroy the town and even its faction.
2. In **Mod settings → Living World**, press **Prepare this save for removing the mod**. Wait for **Living World is off**. If it stops, [keep the mod enabled](docs/FAQ.md#what-if-preparation-stops).
3. Save under a **new name**, then disable the mod. Already disabled it? Re-enable it and load your last save from before removal.

## Reporting a problem

Press **Write a report** at the bottom of the settings and attach the file to your [issue](https://github.com/UrekD/LivingWorld/issues) or Workshop report. For lag, include the [performance log](docs/guide/settings.md#diagnostics). Nothing is sent automatically.

## Compatibility

Use only one world simulation per save. **Rim War, World Domination 2.0** (formerly Experimental), **The News: World Affairs** and **RimPacts** trigger a warning. [Hegemony](docs/FAQ.md#which-mods-are-known-not-to-work-with-living-world) also overlaps. If a mod replaces a raid, trader or visitor event, Living World reports it at startup and in settings. You may lose walking parties, trader town selection or family invitations.

| Mod | What changes |
|---|---|
| Hospitality (Continued) | Guests can travel from towns. Treatment affects local fame. Living World rechecks compatibility with 1.1.8 and newer. A warning about a failed check means the guest integration and family invitations through it are unavailable. |
| Rimsential Spaceports (Continued) | Some spacefaring visitors may arrive by shuttle. For the 1.7 build see the [integration notes](docs/compat-hospitality-spaceports.md). |
| They Remember | Tracks individual memories, including prisoners returned by peace or ransom. Towns remember releases and mood. Version 0.1.9 can log “Could not find player faction” during world generation. |
| World Map in Motion (untested together) | Turn off its *Caravan encounters* and *Colony arrivals and departures*. Disable *Caravans between settlements* to see only Living World's inter-town traffic. Weather, wildlife and settlement effects can stay on. |
| Vanilla Outposts Expanded | Outposts keep their tile. Towns avoid that tile and its neighbours. Occupants don't add to colony strength. |
| Vanilla Base Generation Expanded, VFE Medieval 2 and Classical | KCSG towns keep their layout, size and walls, with no separate loot pile. Garrison, hunger, damage and raid records still apply. Medieval 2's [pillagers](docs/guide/wars.md#raids-on-your-colony) march from a town of their clan. |
| VFE Settlers | Civil settlers keep their layout and defenders. Raids still cost the town. Known problem: handing in a living bounty prisoner can count as a loss or an escape. |
| Geological Landforms | Landforms that exclude visitors or traders also exclude their travelling parties, including commissioned merchants. |
| Vehicle Framework and Vanilla Vehicles Expanded | Vehicle caravans can trade on the road, be intercepted and attack besiegers. Use a caravan on foot to build roads or explore ruins. |
| CaravanOptions (Continued) | Supported speed and road costs enter **Markets → Routes** estimates. |
| Giddy-Up 2 – Continued | Returning merchants can inherit a trader's reserved mount when the transfer can be verified (tested with 2.2.5). |
| Humanoid Alien Races | Weapon upgrades and town defenders' xenotypes respect race restrictions. |
| VFE Classical republics and other factions with one name | A second faction of the same kind gets a number. |
| Combat Extended (1.6 build on 1.7) | Upgraded raiders bring loaded guns and as many spare magazines as they can carry. Upgrades exclude single-use launchers. CE adjusts strength once at arrival. A broken faction sends no war bands or raids. |
| Smarter Combat AI | Controls the raid except for an avenger hunting a sworn target. |
| Mercenaries For Me (Continued) | [Hired attacks](docs/guide/wars.md#raids-on-your-colony) can give advance warning. Your own hires still use that mod's rules. |
| World Tech Level | Limits advances, gear, new factions, xenotypes, tribute, orders and commissions. |
| DPA and RimHUD | See Living World costs in DPA's Modder tab. Add Living World in RimHUD's layout editor for pawn origins and stories. |
| Odyssey | The simulation covers surface towns. Colonies elsewhere receive ordinary arrivals. |

[Compatibility checks](docs/compat-hospitality-spaceports.md#november-compatibility-smoke) found no Living World errors with Trader Ships, Faction Control or Empire Refactored individually. Ship trades, faction counts and Empire colonies were outside those checks. VEF, VFE Empire/Tribals/Pirates/Deserters, VTE, VEE, VRE Saurid/Hussar, Smarter Visitors, Roads of the Rim and Map Preview also ran together in a short check.

## Screenshots

<details>
<summary>Open the gallery, then select an image for full size.</summary>

These test worlds used 0.22, seven pictures 0.19 and 0.21, with development mode off. Some offers and events were staged. Strength is in words for war bands and for what you would face at a town. The Factions page, the faction card and the Town tab still show it as a number.

| | |
|---|---|
| ![Chronicle: News](docs/screenshots/chronicle-news.png) | ![Chronicle: Region](docs/screenshots/chronicle-region.png) |
| World news ranked by significance | Open matters and local news |
| ![The Reeve on the storyteller page](docs/screenshots/reeve-choose.png) | ![Maddened wargs gather at a town, marked on the world map](docs/screenshots/threat-mark.png) |
| The Reeve, a storyteller of the mod's own | Mad wargs gather at a town: the claw mark and the time left |
| ![Chronicle: Factions](docs/screenshots/chronicle-factions.png) | ![Chronicle: Markets](docs/screenshots/chronicle-markets.png) |
| Faction profiles | Town shortages by commodity |
| ![A breakaway faction's settlement preference](docs/screenshots/split-factions.png) | ![Parent and breakaway settlements on the world map](docs/screenshots/split-world-icons.png) |
| The Homebound disposition on a breakaway's faction card | The breakaway's cyan town and its former rulers' purple towns |
| ![Borders on the world map](docs/screenshots/world-borders.png) | ![War fronts overlay](docs/screenshots/world-war-fronts.png) |
| Faction territory around the colony | Battles and marching bands on the War fronts overlay |
| ![Groups on the move overlay](docs/screenshots/movement-map.png) | ![A war band on the world map](docs/screenshots/world-warband.png) |
| Groups on the move and their known destinations | A selected war band and its strength in words |
| ![Settlement tab](docs/screenshots/world-settlement-tab-arms.png) | ![A town held as a tributary](docs/screenshots/world-tributary.png) |
| A town's tab, with market and history folded | A free town paying tribute |
| ![Diplomacy dialog](docs/screenshots/diplomacy-dialog.png) | ![A faction's towns on the Regional desk](docs/screenshots/comms-towns-list.png) |
| Envoy missions | Nearby towns and their follow pins |
| ![Road contract offer](docs/screenshots/world-road-contract.png) | ![Friends inside the walls](docs/screenshots/world-friends-inside.png) |
| A paid road project | A former captive helps your assault |
| ![Attack the besiegers](docs/screenshots/world-siege.png) | ![A town under siege](docs/screenshots/world-town-peoples-siege.png) |
| A caravan can attack the besiegers | A town under siege, and when the attack comes |
| ![Attack the bandit camp](docs/screenshots/world-bandit-camp.png) | ![Bandit camp frequency slider in Living World settings](docs/screenshots/settings-bandit-frequency.png) |
| A caravan can attack a bandit camp | Adjusting how often bandit camps appear |
| ![Option to request military aid](docs/screenshots/aid-call.png) | ![Request a trader from a town](docs/screenshots/request-trader.png) |
| Option to request military aid | Choosing a trader's home town |
| ![Ordering goods from a merchant](docs/screenshots/purchase-order.png) | ![A hostage offer](docs/screenshots/hostage-letter.png) |
| Reserving a merchant's goods | Ransom or peace for a warlord |
| ![Handing over a commission](docs/screenshots/commission-handover.png) | ![Merchants held outside](docs/screenshots/arrival-hold.png) |
| Delivering to the merchant's town | An arrival held outside the colony |
| ![Offer letter with Sell them now](docs/screenshots/commission-sell-now-letter.png) | ![The orders menu of a merchant](docs/screenshots/commission-sell-now-merchant.png) |
| Selling an order's goods on the spot | The merchant's command for all orders, with its menu |
| ![Sending a colonist abroad](docs/screenshots/abroad-menu.png) | ![Called home](docs/screenshots/call-home.png) |
| The Send abroad command on a friendly town | A colonist's home calls for help |
| ![A price on a warlord](docs/screenshots/bounty-letter.png) | ![Asking a held town for goods](docs/screenshots/tribute-goods.png) |
| A bounty on a named warlord | Estimated medicine in the tribute preview |
| ![Bringing a fallen warlord home](docs/screenshots/war-dead.png) | ![A parent's invitation on the People page](docs/screenshots/invite.png) |
| Returning a warlord's body | Tracking a parent's invitation |
| ![A trader's courier quote](docs/screenshots/courier-quote.png) | ![Asking kin to collect a body](docs/screenshots/courier-kin.png) |
| Hiring a visiting trader to return the body | Asking kin to collect it for free |
| ![Peace offer and faction news on the Regional desk](docs/screenshots/comms-peace-offer.png) | |
| Offering peace by radio | |
| ![Call on radio colonist picker on a Chronicle Factions card](docs/screenshots/comms-call-on-radio.png) | ![Dated goodwill adjustments in Recent dealings on the Regional desk](docs/screenshots/comms-recent-dealings.png) |
| Choosing a colonist to make the call | Dated goodwill adjustments |
| ![Town memory and market advice](docs/screenshots/town-memory.png) | ![Records at a rebuilt town](docs/screenshots/place-resettled.png) |
| A town grows after a caravan exchange | A town destroyed and rebuilt on the same day |
| ![The world's legends: peoples and houses](docs/screenshots/chronicle-legends-world.png) | ![The world's legends: ages](docs/screenshots/chronicle-legends-world-ages.png) |
| Legends → The world · Peoples and houses | Legends → The world · Ages |
| ![The world timeline with current grievances, holdings and ruins](docs/screenshots/chronicle-legends-world-now.png) | ![Landing anniversary recap in Region](docs/screenshots/landing-anniversary.png) |
| Legends → The world · How past events affect the present | A second-year landing recap |
| ![A faction's card: origin, rulers, enemy, wars](docs/screenshots/faction-profile.png) | ![A war with its grudge as the reason](docs/screenshots/wars-reasons.png) |
| A faction's card (staged example) | A war that says why (staged example) |
| ![Order from town in a merchant's trade window](docs/screenshots/order-from-town.png) | ![Faction tech settings](docs/screenshots/settings-faction-tech.png) |
| Ordering from a town during a trade visit | The switch Factions learn new ages, among the other parts |
| ![Your relation to a group, as a badge](docs/screenshots/relation-marks-badges.png) | ![The signs style](docs/screenshots/relation-marks-signs.png) |
| Your relation to a group, as a badge | The signs style |
| ![The underlines style](docs/screenshots/relation-marks-underlines.png) | ![Drag the legend by its title row](docs/screenshots/legend-move.png) |
| The underlines style | Drag the legend by its title row |
| ![Resize it from its corner grip](docs/screenshots/legend-move-resize.png) | ![Map detail beside the overlay modes, with a reset](docs/screenshots/map-detail-menu.png) |
| Resize it from its corner grip | Map detail beside the overlay modes, with a reset |
| ![Search filters the settings](docs/screenshots/settings-search.png) | ![The events one war keeps](docs/screenshots/war-focus.png) |
| Search filters the settings | What is known of one war (staged example) |
| ![Who maintains a selected road stretch](docs/screenshots/road-upkeep.png) | ![The commands of a town](docs/screenshots/town-command-icons.png) |
| Who maintains a selected road stretch | The commands of a town |

</details>

## Building

Modders can adjust the numeric simulation settings through XML defs. [Modding tuning](docs/modding-tuning.md) lists the shipped defaults, player-visible effects and a short patch-file example.

Use a Windows install of RimWorld 1.7, .NET SDK 10, `make` and NuGet access for `Lib.Harmony` 3.0.0-rc.3. The project targets `net10.0`. Set `RIMWORLD_DIR=/path/to/RimWorld` if needed. The Makefile and project look for `Assembly-CSharp.dll` in the repo, its parent directories and each one's `RimWorld/` subfolder.

| Target | What it does |
|---|---|
| `make build` | builds the mod into `Mods/LivingWorld/Assemblies/` |
| `make lint` | build + offline check of every XML def field and reference against the game's types |
| `make test DAYS=n PLAN=p` | lint + in-game autotest under the headless harness (see below) |
| `make link` | symlinks `Mods/LivingWorld` into the game's `Mods/` folder so the game loads this checkout |
| `make dist` | writes `dist/LivingWorld/` and `dist/LivingWorld.zip` (override with `DIST_DIR=`) |
| `make release VERSION=x.y.z` | tags and publishes a release (see [Releases](#releases)) |
| `make clean` | removes build output |

### Publishing to the Steam Workshop

Preview the VDF and command with `make publish-dry`. Use `make publish` to build and upload. Set `CHANGENOTE` to replace the latest commit subject.

The script uses SteamCMD on `PATH`, a path set with `STEAMCMD=/path/to/steamcmd.sh` or the `steamcmd/steamcmd` Docker image. It remembers your login name in the ignored `.publish.local`. SteamCMD asks for your password and Steam Guard code and caches the login. If access is denied, check that the account owns RimWorld and has accepted the Workshop agreement.

The first upload creates a public item. Commit `Mods/LivingWorld/About/PublishedFileId.txt` so later uploads update it.

## Releases

For an older version, get `LivingWorld-vX.Y.Z.zip` and its `.sha256` from [GitHub Releases](https://github.com/UrekD/LivingWorld/releases). Unpack the zip into `RimWorld/Mods/`. See the [changelog](CHANGELOG.md) for changes since the first Workshop release, `v0.1.0`.

Tags follow [SemVer](https://semver.org). In `vMAJOR.MINOR.PATCH`, minor releases add features and patches contain fixes.

1. Start with a clean `main` matching its remote and a changelog entry for the version. Preview with `make release VERSION=x.y.z RELEASE_ARGS='--dry-run'`.
2. `make release VERSION=x.y.z` updates `<modVersion>` in `Mods/LivingWorld/About/About.xml`, builds from a clean export, tags, pushes and publishes to GitHub and Steam. GitHub uses the changelog. Steam prefers the BBCode block in `docs/workshop-X.Y.Z-news.md` (also `workshop-X.Y-news.md` for X.Y.0) and falls back to the changelog.
3. After a partial release, rerun to finish the incomplete steps. Use `RELEASE_ARGS='--no-workshop'` if the upload succeeded. Steam uploads repeat. Use `--retag` to allow the current version.

For a Workshop rollback, `tools/rollback-package.sh X.Y.Z` fetches and verifies the old package in `dist/rollback/vX.Y.Z/`. Run the command it prints from the repo root. This keeps today's `docs/workshop-description.bbcode`.

## Testing

<details>
<summary>Test plans, headless setup and history checks</summary>

Run `tools/autotest.sh [days] [plan] [extra game args...]`. The default is ten days of `normal` with a fixed seed. Read `.work/run/autotest.summary` for the result and `.work/run/autotest.log` for details.

| Area | Plans |
|---|---|
| Everyday play, reloads and performance | `normal`, `life` (Peaceful), `load` (last save), `stress` (full planet), `settings` |
| Factions and records | `ages`, `faith-spread`, `faction-profile`, `war-focus`, `why`, `followups`, `followups-census`, `followups-visits` |
| Travel and encounters | `arrivals`, `traffic`, `roadtrade`, `ambush`, `intercept`, `auditfix`. Use `RW_WINDOWED=1` for encounter maps. |
| Other mods | `compat`, `outposts`, `hospitality`, `spaceports` |
| Families and captives | `oath`, `ward`, `prisoners`, `taken`, `courier`, `leavers`, `homeward` |
| Fighters and hints | `fighter-gear`, `signposts`. Both run with and without DLCs. |
| Towns in trouble | `silent` (plague), `ruins`, `drugs`, `refugees` (Royalty), `pollution` and `landrecovers` (Biotech) |
| Wars and diplomacy | `demands`, `rising`, `side`, `diplomacy`, `townmaps`, `agency` (conquest), `agencycore` (Core only) |
| Colony endings | `credits`, `afteryou`. Add `-livingworld-afteryou=last` to abandon the last home, resettle and reload. |
| Removal saves | `agencyremoval`, `reeveremoval`, `faithsremoval` |

**History**

- `history` covers ten years and `history-long` covers 300. Set `LIVINGWORLD_SEED` and `LIVINGWORLD_HISTORY_YEARS` to change the run. `deephistory` exercises the same events after landing.
- `history-twice` compares two 50-year histories in one process. Use `tools/history-golden.sh determinism "" "" history-twice` to compare processes too.
- `history-limit` checks the 550-year limit, clock, saves and replay. Run `history-prelanding` with and without Ideology to check Back, replay and landing.
- `history-start` uses 100, 501 or 0 years for `LIVINGWORLD_HL_CASE=off`, `on` or `zero`. Pass `-livingworld-loadsave=name` for the paused save and first tick.

**Storytellers and town defence**

- `reeve` compares visits on Peaceful. Run with `LIVINGWORLD_STORYTELLER=LW_Reeve` and again without it for Cassandra. `reeve-odds` compares 300 landings. `tools/reeve-census.sh <save data> <save> [days]` runs both storytellers on your save with major threats enabled.
- `threats-world` measures attack rates and losses. Set `LIVINGWORLD_THREATS_WORLD=big` for a full planet. `threats-ping` checks warnings and outcomes. `tools/threats-census.sh [days] [both|normal|big]` counts attacks and chances to help.
- For `threats-map`, select scenes with `-livingworld-threats-map=partial,harm`, prepare a comparison save with `=baseline` or try the last town with `=last-town`. For `threats-join`, try `-livingworld-threats-join=thanked,stray` for rewards and friendly fire. It also checks training on a town's dummies and where a caravan comes in. `-livingworld-entrance-runs=N` plays N towns for the entrance.

**Upgrades and screenshots**

`tools/upgrade-check.sh [--days N] <old package>` runs `upgrade` on a save from that version and on long-played saves in `.work/golden-saves/`. The default is 15 days. Use 20 for two reloads and the first town threat after the grace period.

`tools/uitour.sh` runs `uitour` in a window and captures every page.

Run `tools/uitour.sh -livingworld-tour-focus=history-limits` for the settings dialogs and long Wars rows.
The `movement-300` tour logs the graphics device. Hardware runs require natural cache hits and enforce
p95 limits of 3 ms for sampled frames and 0.25 ms for cached frames. On llvmpipe, lavapipe, softpipe
or SwiftShader a frame can outlast the sampling period. Those runs observe the same number of static
repaints, log actual cache hits and report timing as informational. Both paths check distinct frames,
layer submissions, uploads, allocations and completion.

Run `LIVINGWORLD_TOUR_CAPTURE=1 tools/uitour.sh` to switch Development mode off after startup for gallery screenshots.

`tools/regression.sh` runs the main plans in parallel on the native Linux build. Every game takes one of five
machine-wide slots (`tools/rw-slot.sh`) and waits for free memory, so runs from several repositories share the machine.
It also runs the removal check (`tools/removal-check.sh`): saves with and without a held town, prepared for removal,
saves of a town the colony has helped against animals and saves under The Reeve are loaded in a game without Living World.

`tools/history-golden.sh determinism|record|compare <suffix> [off,list] [plan]` checks that history is deterministic: the same seed and
build must give the same daily history lines and state checksums. `determinism` runs twice and compares the runs,
`record` writes a golden file, and `compare` diffs a run against the golden, optionally with some settings switched
off (a feature that is off, or whose expansion is absent, must not change history). `tools/make-savedata.sh <suffix>
[DLCs…]` writes a save-data folder's `ModsConfig.xml` for a set of expansions; `--all` makes the standard set
(`-nodlc`, `-ideo`, `-bio`, `-roy`, `-ano`, `-ideobio`). With a plan (`history-long`) the tool runs that plan; `GOLDEN_INERT=1` runs
with deep history switched off (`LIVINGWORLD_P1_INERT=1`: the build then has to reproduce the golden recorded before it).

The games run under the headless harness of [ColonyScale](https://github.com/UrekD/ColonyScale)
(`tools/headless/run-game.sh`: offline, Xvfb, the Windows build under portable Wine or the native Linux build). Check
it out next to this repo as `colony-scale`, or point `RW_RUNNER` at its `run-game.sh`. `RW_GAME_DIR=/path/to/RimWorld`
picks the install to run (for example a native Linux build). The tests need a save-data folder with a
`Config/ModsConfig.xml` enabling Harmony, Core, the expansions and `urekd.livingworld` in `.work/savedata/`.

</details>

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

Players whose feedback changed the mod. Thank you!

- **Chris_::;[NOR]** (Steam) asked whether animals, insects and mechanoids could attack other factions too, with a mark
  on the world map and a way to join the fight. Now they attack towns, and your caravan can help against animals (0.21).
- **DK 47423** (Steam) was warned of a war band of "100 something" and met three people. Letters and the world map now
  tell the strength of a band in words (0.19.1).
- **schraider** (Steam) asked for ways to wear a town down with waste or drugs, or to start a revolt. Pollution and hard
  drugs can now harm a town, and your silver can back a rising (0.11). schraider then asked for tainted food that
  brings shamblers or metalhorrors. Infected meals can now bring an outbreak, and the dead can walk in a silent town (0.17).
- **CordialVillain** (Steam) wanted to stop factions from advancing in technology, or to set them back. There is a setting for the
  one and a button for the other (0.1.0).

## License

[PolyForm Noncommercial 1.0.0](LICENSE): free to use, modify and share for any noncommercial purpose; commercial use is
not allowed. Copies must keep the license and its `Required Notice` line, which credits UrekD. No warranty. This covers
the code in this repository only, not RimWorld or the third-party projects above.
