# Changelog

All notable changes to Living World are listed here. Format: [Keep a Changelog](https://keepachangelog.com/en/1.1.0/);
versions follow [SemVer](https://semver.org/) (minor = feature release, patch = fixes only).

## [Unreleased]

### Known issues in 0.4.0
- Early in a game, a tiny raid (even a single raider) can make its leader a named warlord, so several "warlords" appear
  within the first weeks and Legends fills with their deeds. Fix planned for 0.5.
- Small raids still march across the world map as visible war bands, which makes a one-raider raid look larger than it is.
- With Hospitality 1.1.8 or newer, Living World's visitor-invitation adapter switches itself off (a warning in the log);
  invitations through Hospitality guests are unavailable until the compatibility fix.
- Fighter requests from visitors do not yet say how many days the colonist will be away.

### Planned for 0.5
- Following a war on the map (war focus), counting and cycling groups that share a tile, road upkeep on a selected road,
  search in the mod settings.
- Map detail reachable from the world-map overlay menu; clear friendly and enemy marks on world groups (three styles,
  can be switched off) replacing the coloured rings; smoother movement of marks; a movable legend; new icons for town
  commands and the overlay menu.
- Compatibility: Living World leaves Empire Refactored's colonies alone.

Plans can change; this list says what is being worked on, not a promise.

## [0.4.0] - 2026-12-19

### Added
- Linked falls and ruler names in Legends, town recoveries from announced famines, breakaway settlements'
  earliest recorded town, and a brief emphasis on the siege band a Region row jumps to.
- Robbery reports on followed towns, visitor recollections of returned war dead and dated goods and arrivals on
  the town tab's road rows. All three are experimental and off by default (Settings); the data keeps recording
  while hidden, so turning one on shows the history gathered so far.
- Groups on the move marks your relation to a group's faction on the ring outline (green friendly, red hostile),
  keeps its own rim for live sieges and gives returning groups a small pennant; a hostile merchant keeps its
  merchant icon and the ring carries the hostility. The legend's key explains stop marks by group kind, outbound
  and inbound order, the trade ribbon and the old-battle mark. *Map detail* in the mod settings
  trims extra marks (*quiet*) or keeps the extra marks of visible stops and of goals near your colonies
  (*colony-focused*); the legend folds
  away when the list would not fit. All display only — the simulation never changes.
- Players using HugsLib see a short update note for this version.

### Changed
- New worlds generate their history between frames behind a progress window instead of one long step that
  froze the game. The history itself is unchanged.

### Fixed
- Party icons on the world map keep their upright orientation at the closest zoom (they were turned 90 degrees).
- Vanilla Expanded Framework no longer logs "Error patching" for Living World at startup.

### Testing
- The v0.4 readers ship red-first case suites (`followups` plan): Legends joins, recovery chains, breakaway
  legacy lines, robbery scope, visitor visit contexts, road pair-days and removal cleanup. Their exposure gates
  run as their own plans (`followups-census`, `followups-visits`); these features ship gated on measured numbers
  (followups-census / -visits).
- The map detail selector is verified display-only: identical journeys, letters and public totals under all three
  choices; the legend stays readable at 1280×720 under every choice; 300 parties keep the overlay's work bounded;
  resetting changes appearance only; quiet measurably draws less; a dormant overlay adds no work.

## [0.3.1] - 2026-12-14

### Changed
- Bandits on the world map have their own masked icon instead of the war band swords, also in the
  Movement legend and the inspect pane. Tribute convoys, kin collections and hired couriers get their own icons.
- New Workshop preview image.

### Fixed
- Developer mode accepts up to 550 years of history for new worlds. Ordinary play keeps its 100-year limit.
  Very old wars and events keep their correct ages.
- Heavy traffic no longer prevents the first overdue bandit camp near a colony. This one launch can exceed
  the peaceful traffic limit while respecting the overall party cap.
- Disused roads can wear down again when a caravan completes the last missing link of a town route.
  Roads built by the player keep their grade.

### Testing
- Movement tours now check the saved visitor's actual direction and let slow windowed repaints finish.
  They report software-renderer timings separately from hardware performance checks.
- The upgrade check now loads v0.3.0 settings, including the default bandit camp frequency.

## [0.3.0] - 2026-12-14

### Added
- Choose *Groups on the move* in the world map overlay menu to count groups, see known destinations and
  jump to them. Development mode offers an optional layer showing intentions and pending journeys.
- Adjust *Bandit camp frequency* from 0× to 3×. The default is 1×.
- Breakaway factions favour different settlement sites and get colours that contrast with their former rulers.
- Ask kin to collect the war dead for free at peace, or hire a visiting trader as a courier.
- Open *Chronicle → Legends → The world* to explore peoples, ruling houses, wars, ruins and ages.

### Changed
- Redrawn icons for world-map parties (war bands, merchants, visitors, envoys, settlers, refugees) and the
  Chronicle, borders and roads buttons: bolder shapes that stay readable at small sizes and in any faction colour.
- Settings toggles sort A–Z by translated name within each group.
- Adding Living World after landing skips prehistory, even on day one.
- Passenger aging, health changes, pregnancy and corpse rot pause aboard Living World parties.
  Pregnant colonists cannot take new fighter contracts.
- When upgrading from v0.2.0, an unresolved raid can cost its town up to its original levy (the smaller of
  the garrison and raid points). Duplicate copies of a passenger halt recovery. Load an earlier backup.

### Fixed
- Loading preserves the active faction treasury, pending splits and market supply records. Shared road segments
  stay maintained when one route closes and another still uses them.
- Returning parties retain unpaid silver. Preparing a save for removal stops if property or passengers
  still need recovery. Failed meal sales and ransoms no longer take goods or prisoners without payment.
- Captured towns no longer pay their former owners' bills. Orders, aid, levies and breakaways check who
  owns the town. Expired requests and cancelled trades no longer earn credit.
- A full party list blocks new colony trips before you pay or send a colonist. Joining refugees
  remember their home town, and deaths in custody no longer leave a captive listed as alive.
- Automatic road encounters respect major threat settings. When two bands reach the same caravan,
  the second can continue its journey. Tribute truces postpone queued reprisals.
- Private destinations stay hidden in ordinary play. Market advice gives dated estimates. War records
  credit the right opponents, and destroying a last town can now record its people's fall.

## [0.2.0] - 2026-12-06

### Added
- Deep history: the years before you land can run from 0 to 100 (default 2). Rulers age and die and their heirs
  follow, peoples fall and may return when a town rises, factions that lose too much collapse and slowly relearn,
  dark and golden ages, coalitions against a faction that grows too big. Milestones are kept as legend records the
  chronicle never prunes; *Export legends* lists them by year.
- World traffic (setting, default Busy): towns send merchants and travellers out more often; Busy and Bustling let
  merchants reach towns farther along finished roads. Travellers and pilgrims visit friendly towns and nudge goodwill
  a little. The party cap slider goes up to 300 (an exact value up to 5000 can be typed in, experimental).
- Bandit camps (setting): pirate bands camp for a few days where travellers pass, near your colony or beside a road.
  They may rob or turn back merchants and travellers, a neighbouring town may clear them, and your caravan can attack
  a camp and take what it held.

### Changed
- License: PolyForm Noncommercial 1.0.0 (noncommercial use, credit required); the package now includes LICENSE.
- The News: World Affairs and RimPacts are flagged as not compatible, like Rim War and World Domination.

## [0.1.0] - 2026-12-05

First Workshop release (proof of concept, work in progress).

### Added
- A living world map: towns with population, prosperity, garrisons, unrest and ten commodity kinds; seasonal food,
  shortages, plague, blight and fairs; settlements grow, starve and fall.
- Factions with temperaments, treasuries, grudges, wars, peace, splits and technology ages (switchable and
  resettable in the settings); new peoples arrive when others are wiped out.
- Rulers with goals and ruling houses that last for generations.
- Raids, caravans and visitors that travel from real towns and bring news.
- Notable people who come back: merchants, warlords, freed captives, colonists' families.
- Blood feuds, mercenary contracts, ransoms, commissions and your own envoys.
- A Chronicle tab with the world's history and your colony's legend.
- Compatibility with Hospitality and Spaceports; every subsystem can be switched off, and a save can be prepared for
  removing the mod.
