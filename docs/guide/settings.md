# Living World settings

What every setting in the Living World mod settings does, what you will see in game, and what range is safe to
use. Plain English, checked against the mod.

Open it from the mods menu: **Mod settings** next to *Living World*. The window has two columns and scrolls.
A **Search settings** box at the top filters the window as you type: matching rows stay, the rest go; *clear*
removes the filter, and the window says so when nothing matches. A row whose prerequisite is off says why under it,
and what you stored behind a closed gate shows too. The settings are saved with the mod and shared by all your
saves — the one exception is *Prepare this save for removing the mod*, which belongs to a single save. Most changes
take effect straight away and are safe mid-game; the few that are not say so below. The pre-landing history settings
below only change what a **new** world starts with.

Under the search box, a **Glossary** button opens a window explaining the mod's numbers and terms — renown,
goodwill, unrest, price factor, prosperity and strength — in plain words.

If a mod Living World cannot work with is active, its name appears in red at the top of the window (and a letter
names them; the letter arrives once per list of conflicting mods and comes again if the list changes).
Nothing is switched off for you.

## World simulation

The big list of checkboxes, and one slider. Everything here starts ticked except *Frontier expeditions*
(experimental, off by default). Turning one off stops that part of the simulation; the rest carries on.

- **Settlement economies** — Towns grow, produce and consume goods, and starve or prosper. Much of the
  simulation leans on this one: with it off, towns stand still where they are, and the trade, prosperity and
  shortage world overlays become unavailable (the menu says they need the economy simulation).
- **Sickness in towns** — On by default with settlement economies. Plague lasts 18 days. With this setting on, outbreaks are twice as likely near your colonies after landing. Hunger and a shortage of medicine each double the daily toll. Switching it off ends current outbreaks and restores instant plagues.
  After three days only food and medicine pass the gates. Medicine worth 40 silver at market can save a life. Plague patients get medicine before anyone with an addiction. Save a third of those at risk for 12 goodwill.
  A group that left before the gates shut can take plague one town farther. Let them in and your colonists risk catching it after 12 hours. Disabling plague in the scenario skips the question and protects your colony. Closing the question sends them home. They leave after a day without an answer.
  With conquest on, a town that loses more than half its people falls silent. Capitals, last towns, towns with a map and towns protected by a quest survive. A caravan can explore the ruin once.
- **Faction diplomacy** — Factions form alliances, declare war and make peace with each other.
- **Warfare between factions** — Factions at war send war bands against each other's settlements.
- **Conquest and razing** — Settlements can be captured or destroyed, and factions can be wiped out.
- **Hold conquered towns** — When your people win an assault on a town, you may hold it as a free town allied to
  you instead of razing it. It pays you tribute (you set the rate) and may rise against you if pressed too hard.
  While it is at war you are asked whether to stand with it, and when a war band marches on it you may pay for
  defenders. Off: a won assault destroys the town, as in vanilla. Towns you already hold stop paying tribute and
  stop growing restless, but the world still tracks them: a held town whose faction is defeated or turns against
  you can still be lost or revolt.
- **Hire war bands** — Pay a faction that is not your enemy, and is already at war with one of yours, to send a
  war band against one of that enemy's towns. Needs faction diplomacy, parties on the world map and warfare.
  Off: a hire whose envoy has not answered yet comes to nothing (the silver comes home); a band already marching
  still fights.
- **Arms to the front** — Weapons you sell or give to a town whose faction is at war strengthen its defence (the
  setting's tip shows how much; medicine counts at half its value). The arms are used up in battles and over
  time. Its enemies who are not yet hostile to you hold it against you. Off: sales count for nothing, and arms
  already sold stop helping until it is on again.
- **Sieges and relief** — A war band that reaches a village, town or city camps before its walls for a day or two
  before it storms, and the town eats into its food meanwhile. A caravan of yours can attack the camp and break
  the band. You are told when an enemy marches on a friend's town near you, or on a town or faction you follow.
  Off: bands storm when they arrive, as before.
- **Bandit camp frequency** (slider, 0–3×) — Bandits from a pirate town camp on a tile near a colony or a road, stop
  a travelling merchant that enters it, and can be attacked by a caravan. They ask your own caravans for a toll; see
  [Bandit camps](wars.md#bandit-camps). The slider sets how often new camps
  launch and how many may exist; the tip shows the limits at the chosen value. At 0 there are no camps, and those
  standing go home. Vanilla storyteller raids use their own schedule and are unaffected.
- **Wars to take back lost towns** — A faction that lost towns it founded wants them back from whoever holds
  them now, including a town you hold as a free town. Relations sour, rulers vow to take them back, wars are
  declared for their return, and war bands prefer those towns. This changes how the world's history unfolds.
- **New settlements** — Prosperous factions send settlers to found new settlements.
- **Frontier expeditions** (experimental, off by default) — Prosperous factions scout far land and send settler
  columns to found towns 30–80 tiles away. With it off, they do neither.
- **Factions learn new ages** — Factions can rise above their kind's tech level through prosperity, trade, taking
  advanced towns and colonists who teach them. Off freezes them where they are: ages already learned stay in
  effect, none is gained. See *Reset faction tech levels* below.
- **Parties on the world map** — The merchants, war bands, settlers, envoys and similar groups the mod sends out
  travel visibly across the world map. Off: those groups stop travelling and the storyteller's raids arrive the
  vanilla way; caravans you control still travel the map as usual.
- **Raids come from real settlements** — When the storyteller sends a raid, a war band — or, when the raid is small,
  a raiding party — sets out from a hostile settlement and travels to your colony. You get a warning and can meet it
  on the way. Off: vanilla raids.
- **Military aid from real towns** — An ally answers a call for military aid (and sends its own reinforcements)
  from one of its towns near you, with at most a share of that town's garrison and never its last defenders (the
  tip shows the share and the reach). The town is weaker until its fighters return, and those who fall do not.
  A held town's levy stirs unrest. Off: vanilla aid.
- **Requested caravans walk from a town** — When you request a trade caravan, you pick which town sends it, and
  it walks to you from there with that town's goods. Off: vanilla.
- **Arrivals wait out a quarrel** — Merchants or visitors who reach your colony while a group of their enemies is
  on your map wait nearby for up to a day, or go home if you send them away. Off: they come in at once.
  Hospitality's guests keep Hospitality's own question.
- **Dynamic market prices** — Trade prices follow each settlement's supply and demand.
- **Notable people** — Leaders, warlords and merchants with their own history, who come back to your colony.
- **Trade requests read the world** — Special trade requests come mostly from nearby towns that are short of
  something, and ask for what they lack. Filling one restocks that town and raises your name there. Off: vanilla
  trade requests.
- **Orders from visiting merchants** — A merchant who visits your colony can bring cloth, components or medicine
  from their town's spare stores on a later visit, at a premium paid when the goods arrive. Off: no new orders;
  open ones are called off and the goods go back to the town.
- **Territory and borders** — Settlements claim the land around them. Factions whose lands touch grow rivalrous
  faster, new towns are only founded on free or their own land, and nobody settles inside your colony's reach.
  Off: the older rivalry by distance alone, and founding anywhere. Several world map overlays need this on.
- **Roads** — Towns that trade a lot build roads between them (neglected roads can decay if builders or endpoints
  disappear or turn hostile), and your caravans can build roads. A road joins your colony to the towns along it:
  their merchants and visitors come more often and think better of you. Built roads stay when this is switched
  off.
- **Road contracts** — Towns near your colony that trade a lot but cannot build a road may offer your colony
  silver to build it for them. Needs *Roads* and the economy. At most one offer is open at a time, and offers
  come at most once a month, none in your first 15 days.
- **Town maps follow the world** — When you attack a town, its map reflects the town's state in the simulation:
  bigger towns have larger grounds, defenders follow how full its garrison is, and loot follows its wealth. Quest
  settlements keep vanilla maps. Off: vanilla maps; maps already generated stay as they are.
- **Friends inside the walls** — Captives you set free who live in a hostile town keep part of its defence away
  from the gate when you attack it (the tip shows how much), and send word when its map is made. Needs *Town
  maps*. Colonists with family or a home in a town you attack take it hard.
- **Hostages** — A warlord, ruler or ruler's close kin held in your cells keeps their town's war bands away: they
  come from its other towns instead (never fewer raids). While at war with you, their people renew the ransom
  offer, offer peace for their return, and in time come to free them (only with standard danger). One hostage per faction counts.
- **Colonists abroad** — Send a colonist to teach at a friendly town that knows less (goodwill and fame) or to
  learn at one that knows more (skill). A colonist whose home town is attacked may ask to go and defend it.
- **Bounties** — A faction at war may put a price on a named warlord of its enemy who threatens you: kill them,
  or take them alive and hand them over, and it pays. A town's warlord rides out with one of its war bands at a
  time, and the band shows who leads it. No price is offered in your first 15 days.
- **Return the war dead** — When someone of another faction you know by name dies and leaves a body, their people
  may ask you to bring it home — with your own caravan, kin at peace, or a hired trader (needs *Parties on the
  world map*). They remember the return. A raid to avenge them can be called off before it sets out.

## Expansions

Settings that need an official expansion (DLC). Without the DLC the row is greyed out and says which one it needs.

- **Faiths spread between towns** (needs Ideology, and not classic mode) — Every town has a mix of ideologies.
  Its rulers' faith pulls on it, neighbouring towns and trade bring other faiths in, and conquerors leave theirs
  behind. A town whose people mostly follow another faith than their rulers' is restless, and the faiths of two
  factions change how they feel about each other. See it in the faiths world overlay, on each town and on the
  Factions page. The data stays when this is switched off.
- **Peoples of the towns** (needs Biotech) — Every town has a mix of xenotypes, seeded from what its faction's
  people are and its neighbours. Raiders, guards, traders and visitors from a town are its people, at the same
  raid strength. The data stays when this is switched off.

## News

How much of the world's news reaches you, and what the world map shows.

- **World news letters** — A button that opens a menu of the three modes; the current one is ticked:
  - **off (chronicle only)** — no letters; the news is still recorded in the Chronicle.
  - **digest** — one combined letter every few days (see below), most relevant news first. News about things you
    follow arrives as its own letter sooner, a few per day at most.
  - **every notable event** — a letter for each notable event as it happens.
- **Digest every … days** (slider, 1–15, default 5) — How often the digest letter goes out. Only used while the
  letter policy is *digest*.
- **World map overlay** — A button showing the current overlay; it opens a menu of the modes (one at a time):
  off, faction territory and borders, war fronts and recent battles, trade routes and merchants, prosperity of
  each town's land, overall shortage of goods (which then offers all goods by consumption, or one good), faith of
  each town's land (with Ideology), and groups on the move. Modes that another setting blocks say why when you hover
  their menu row (for example the borders overlay needs *Territory and borders*, the trade and prosperity ones need
  the economy simulation). The same menu is on the world map's button row — the button is lit while any overlay is on
  and shows the icon of the mode that is on.
- **Map detail** (button opening a menu of the three looks, the current one ticked; a *Reset map detail* button
  appears while another look shows) — How much extra the world
  map draws: a dashed line from each moving group to its public destination. *Current* draws that line for every
  group with a known public destination — flights and groups without one get no line; *quiet* draws none of them;
  *colony-focused* keeps only the groups that have stopped or head somewhere near your colonies. Display only — it
  never changes news, counts or the simulation. The world map's overlay button carries the same three looks and the
  reset in its menu.
- **Group relation marks** (button opening a menu of the four styles, the current one ticked) — Which pair of marks the world map
  puts on a group: a mark means the group belongs to you or a known ally (friendly), or to a known hostile (enemy);
  neutral, unknown and hidden owners get no mark. The small button beside the overlay picker on the world map
  switches between off and the last look. Display only.
- **Reset legend position** — Puts every moved or resized overlay legend back where it starts; it shows only while
  a legend sits away from its default spot.

## Scale

How dangerous, big, fast and populated the world is.

- **Danger from the world** — A button opening a menu of two choices (default standard), the current one ticked.
  - **standard** — With major threats on, strong neighbours may demand tribute and peoples can send raids of
    revenge or come to free a hostage. Raiders whose people have learned new ages may carry better weapons,
    a dread warlord can bring more fighters and raiders whose ruler swore revenge flee later.
  - **as vanilla** — Turns off those additions, withdraws tribute demands and calls off revenge and rescue
    raids that have yet to set out. Turning off major threats also withdraws those demands and raids.
    Bands already marching go on. The storyteller can still send raids from real towns led by a warlord or
    an avenger. War bands can still meet your caravans on the road. Bandit camps have their own slider.
- **History before landing** (slider, 0–100 years, default 30) — When a new game starts, the world lives through
  this many years first, so it already has wars, ruins and legends. Over the years rulers die, peoples fall and
  rise, and ages come and go. Large worlds and long histories take longer to generate. 0 skips it. Only new
  games are affected; existing saves keep the world they have.
- **Generate the history while choosing the landing site** (default on) — The site is chosen knowing the wars, ruins,
  borders, roads and rulers. Off: the history runs after the colony lands.
- **History time-lapse** (off, light or full; default light; only with *Generate the history while
  choosing the landing site*) — The borders change on the map while the history generates, then the recorded events
  replay on it. Light keeps the key events; full replays every one and falls back to light when the
  map redraws slowly. Off shows a progress window only.
- **Years between redraws (Light)** (1–50, default 5) — For the light time-lapse. A short history redraws more often, at
  least about eight times.
- **Show the estimated time remaining** (default on) — The time left, next to the progress bar while the history
  generates.
- **Parties on the map at most** (slider 0–300; above 60 it moves in steps of 5) — The cap on world-map parties.
  While playing, the label also shows how many are on the map now. A few slots are kept for parties heading to
  your colony, so busy NPC traffic cannot fill the map. A typed exact value is offered below the slider; above
  300 it is experimental and untested and may cost performance. At 0 nothing launches and raids arrive the
  vanilla way.
- **World traffic** — A button opening a menu of the four levels (default busy), the current one ticked: how often towns send
  traders and travellers to one another. War bands, envoys and settlers are not changed, and history generation
  is not affected. Busier levels put more on the map — raise the cap below if you do.
- **Towns send travellers to each other** — Friendly towns send small groups of travellers and pilgrims to one
  another. They are seen on the world map and only nudge goodwill a little. Needs *Parties on the world map* and
  the economy simulation.
- **World pace** (slider, 25%–300% in steps of 5%, default 100%) — How fast the world changes: growth, trade,
  wars.
- **War bands reach you within … hours at most** (slider, 6–120, default 48) — Distant war bands force-march so a
  raid never takes longer than this to arrive. Only matters with *Raids come from real settlements*.
- **Planned merchant travel limit in hours, excluding stops** (slider, 6–120, default 48) — The planned travel
  time of merchant caravans is capped at this.

## Experimental

Robbery reports and dated road history start off. You can turn them on later to see what the towns have recorded.

- **Robbery reports on followed towns** — A followed town remembers robberies near your colony over the last seven days.
- **Dated road history rows** — A town's Living world tab separates goods actually delivered along its roads from
  merchants who merely arrived there.
- **Visitor recollections** (on by default) — A visitor may thank you on arrival for the latest help you gave
  their town in the last 30 days. Breaking a siege, returning the dead, freeing a prisoner, filling a plea
  and building a road for the town all count. Inspect a visitor to read the account. The town gives thanks
  once per deed. The first colonist thanked in conversation gets a mood boost and likes the visitor more
  for five days. Turning this off stops new thanks and the mood and opinion boosts they give.

## Diagnostics

For reporting problems to the mod author. Neither costs anything noticeable in play. In the window these two rows sit with the three switches above, in one alphabetically sorted group under *Experimental*.

- **Performance log** — Writes one line per in-game day to a CSV file in the save-data folder: how long the day
  took in real seconds, the average cost of a tick and a frame, and
  the time spent in Living World's systems and other known heavy mods. Ticking it starts the log at once and the
  file path appears under the box. It stays on until you switch it off **and restart the game**. Send the file to
  the mod author when reporting lag.
- **Record runtime compatibility diagnostics** — A passive recorder for troubleshooting patch and performance
  problems; restart RimWorld to apply it. While it is on, the settings show its status (performance callback,
  trace file, save), its progress at normal and maximum speed, whether the world map has been seen across a
  Living World day, and the file path with a button to open the folder.

The button **Write a report** below them writes one text file for a bug report: the versions of the mod and the game, your
mod package IDs, changed settings, world counts and recognized error types and methods. It leaves out paths, your user name
and the names of saves, colonies and people. Windows opens the folder. On Linux and macOS, or if opening the folder fails, a window shows the full file path. You can select and copy it. Nothing is sent.

## Looking after a save

Buttons at the bottom of the window, shown while a game is running.

- **Prepare this save for removing the mod** — After a confirmation: disbands all parties on the world map,
  switches the whole simulation off in this save, and removes the colonists' memories from the mod and its
  social log lines (they do not come back). Other saves are not affected. Save the game afterwards; the save then
  loads cleanly without Living World. A message says how many parties were disbanded.
- **Switch Living World back on for this save** — Only appears while a save is prepared for removal; it undoes
  the preparation and rebuilds the world state.
- **Reset faction tech levels** — After a confirmation, sets every faction back to its kind's tech level and
  clears its progress toward the next age. Towns that grew on the higher level are brought down at once. Factions
  that split off to keep the old ways, and new peoples, stay as they are. This does not change the *Factions learn
  new ages* setting. This save only, and it cannot be undone.
- If the save's record data ever becomes invalid or exhausted, Living World pauses its simulation in that save and
  says so: you can keep playing and saving, restore an earlier save, or prepare the save for removing the mod.

## Tips

- Use the **Search settings** box to find a setting by name or by what it touches (*roads*, *tribute*, *overlay*);
  a row whose prerequisite is off says why under it.
- Settings are shared by all your saves. If you tweak one for a single playthrough, remember it applies
  everywhere else too (the removal preparation is the only per-save exception).
- Most settings are safe to change mid-game. The exceptions worth knowing: town maps already generated stay as
  they are; built roads stay when *Roads* is switched off; open purchase orders are called off when *Orders from
  visiting merchants* goes off; a hired band already marching still fights after *Hire war bands* goes off.
- An empty world map? Raise *Parties on the map at most* and *World traffic*. A laggy world? Lower *World pace*,
  the cap, or the traffic level.
- Overlays need the matching simulation switched on; the menu tells you which when it is blocked.
- The pre-landing history settings only change a new world's history; existing saves keep their world.

See also: the [FAQ](../FAQ.md) for questions players have asked.
