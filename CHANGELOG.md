# Changelog

All notable changes to Living World are listed here. Format: [Keep a Changelog](https://keepachangelog.com/en/1.1.0/);
versions follow [SemVer](https://semver.org/) (minor = feature release, patch = fixes only).

## [Unreleased]

## [0.5.2] - 2026-12-22

### Fixed
- Warlords lead only real war bands: a band needs at least five fighters and 500 raid points, both to make its leader a
  warlord and for a town's existing warlord to ride along. Smaller bands set out and arrive without one.
- The movement legend wraps its long rows instead of cutting them off at the default width.

### Added
- A player guide in the repository (docs/guide): wars, rulers, trade, groups on the move, history and settings.

### Known issues in 0.5.2
- Small raids still march across the world map as war bands, now without a warlord. They get their own look in a later update.
- A booked courier trip can be cancelled at the moment the merchant group leaves; on some PCs this happens often. Nothing is
  lost (no fee is charged and the body can be booked again), and the cause is being worked on.
- On modlists with many factions, the log can show a harmless vanilla error ("Could not get a unique fixed deity name") when
  Living World creates a client or rebel faction.

### Planned for 0.6
- 0.6.0, clearer screens: the faction card, town tab, legends, news and map legend get easier to read and to click through,
  settings open menus, a glossary explains the numbers, and a new world starts with a short welcome letter.
- After that, balance: wars, raids, letters and news, and small raids shown as raiding parties.

Plans can change; this list says what is being worked on, not a promise.

## [0.5.1] - 2026-12-21

### Fixed
- With Hospitality 1.1.8 or newer, inviting guests through Living World works again: the adapter now checks Hospitality's
  rewritten methods after every rebuild instead of switching itself off.
- A ruler who visits too poor to bring the promised gift no longer arrives in silence: a short courtesy letter says so, and
  your colonists still enjoy hosting them.
- War focus: a war whose cause it shared with an already-ended joined war no longer claims that war's deeds (display only).
- The warning about Living World being installed twice keeps the folder names' exact capitalisation.
- More of the mod's text can be translated (settlement tiers, the chronicle button, world-talk interactions), and counts in
  the settlement panel use the right singular or plural.

### Changed
- New screenshots for the README and the Workshop page, showing v0.5: relation marks, the movable legend, map detail,
  settings search, war focus, road upkeep and the new town command icons.

### Known issues in 0.5.1
- Small raids still march across the world map as war bands, and a town's existing warlord can still lead a very small raid.
  Fix planned for 0.5.2.
- A booked courier trip is occasionally cancelled when the merchant group leaves; nothing is lost (no fee is charged and the
  body can be booked again). Fix planned for 0.5.2.
- The movement legend can cut off its longest relation rows at its default width; widen it with the corner grip. Fix planned
  for 0.5.2.
- On modlists with many factions, the log can show a harmless vanilla error ("Could not get a unique fixed deity name") when
  Living World creates a client or rebel faction.

### Planned for 0.5.2
- Warlords lead only larger war bands, with a higher bar to become one; the courier booking fix; the legend rows wrap.

### Planned for 0.6
- User experience, balance and player enjoyment rather than big new features: clearer marks, legend and settings, fewer and
  better news items, a pass over war and raid balance, and small raids shown as raiding parties.

Plans can change; this list says what is being worked on, not a promise.

## [0.5.0] - 2026-12-20

### Added
- Frontier expeditions (experimental, off by default): prosperous factions scout far land 30–80 tiles out and,
  on a good report, send settler columns to found towns under the ordinary settler rules.
- A faction's card (*Profile* on a Factions row, in the *Diplomacy* header and on a war's names): its origin, its
  recorded rulers with how each came to power, its foremost enemy over the wars on record and its largest town, each
  fact dated and "not recorded" where the chronicle has lost it. Wars on record are the active ones and those that
  ended within three years, and the card prints that window.
- The focus of one war (*Focus* on a Wars row): the events the chronicle keeps for it in order, the towns it attacked
  more than once, the town named in the war's cause and who holds it now, relief the colony is credited for breaking,
  and the gap where the war counts battles no entry shows. A war whose end account did not survive says so. Reading it
  changes nothing: no new field on a war, and every saved war reads as before.
- War reasons say why: a grudge war reads "an old grudge against X (most recently, they plundered Y)" when the
  grievance was written as something they did; first-person or foreign-language reasons keep the plain label, and
  saved wars keep their text. The Wars page row tooltip adds the declaration date, the declaration as the chronicle
  told it and what each side now holds against the other.
- Groups that share a world-map tile are counted ("N groups on this tile") and can be cycled one by one; the
  selection moves to the next group on the tile.
- A selected road stretch shows its upkeep in the town's *Living world* tab: the towns and road contracts behind
  the link, the crew phase it is in, and whether it is a world road, shared, mixed or wearing down.
- The mod settings are searchable: type to filter by translated name, and a row explains when a feature is
  unavailable because a prerequisite or another mod is switched off.
- *Map detail* is reachable from the world-map overlay menu as well, beside the overlay modes, with a reset.
- Trades build friendships: completing a trade with a visiting merchant records the silver that settled and makes
  your colonist someone the merchant greets on later visits. Gifts do not count as trades, and *Notable people*
  being off writes nothing.

### Changed
- Groups on the move show your relation to their faction with a mark beside the group instead of the coloured ring
  outline: three styles (badges, signs, underlines) plus off, switchable under *Group relation marks* in the
  settings. Only friendly and hostile groups are marked; neutral, unknown and hidden owners get no mark. Display
  only — it never changes news, counts or the simulation. The emphasis ring of a Region-row jump and the
  Development-mode diagnostics keep their rings.
- The overlay legends can be moved (drag the title row) and the movement legend resized (corner grip); the
  placement is remembered, clamped to the screen, and has a reset button in the settings.
- New icons for town commands, the overlay menu and the movement legend (41 textures, wired at the command sites,
  the overlay menu's leading column and the legend's flight headers).

### Fixed
- Tiny early raids no longer mint named warlords: a band crowns a town's first warlord only with at least three
  fighters and enough raid points (3 fighters / 300 points by default). An existing warlord still leads and swaps.
- Fighter requests from visitors say how many days the colonist will be away, as the dispatch estimates the walk;
  it says so plainly when no number can be made.
- Marks and rings follow their group every frame, so they no longer jump between position samples (the reported
  close-zoom jitter).
- Living World active twice (a local copy and the Workshop copy, both enabled) is caught at startup: one loud
  error naming both folders and a one-time main-menu dialog. Keep one copy; if it happened, disable one and reload
  the save without saving in between.
- Empire Refactored player colonies are left alone: their faction rows stay out of the world simulation indexes
  and no ruler simulation runs on Empire's faction.

### Known issues in 0.5.0
- With Hospitality 1.1.8 or newer, Living World's visitor-invitation adapter switches itself off (a warning in the
  log); invitations through Hospitality guests are unavailable until the compatibility fix planned for 0.5.1.
- Small raids still march across the world map as visible war bands, which makes a one-raider raid look larger
  than it is (the warlord part above is fixed).
- A war whose cause was shared with a joined war can stay ambiguous after the joined war's record is pruned
  (display only; the war itself is unaffected).
- The duplicate-install warning can show the folder names with changed capitalisation (cosmetic).

### Planned for 0.6
- User experience, balance and player enjoyment rather than big new features: clearer marks, legend and settings,
  fewer and better news items, a pass over war and raid balance, and small raids shown as raiding parties.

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
