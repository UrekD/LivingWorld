# Living World settings

Open **Options → Mod options → Living World**, from the main menu or while you play. **Search settings** filters both columns. Press **clear** to restore the list. An inactive row explains what it needs and remembers your choice. **Glossary** explains terms and numbers. Red names warn of [conflicting mods](../FAQ.md#which-mods-are-known-not-to-work-with-living-world).

Most choices affect all saves. Exceptions include frontier expeditions and the [buttons for the current save](#looking-after-a-save). History settings affect new worlds. Rulers and basic prisoner tracking have no separate switches.

## World simulation

These switches start on in a fresh installation. The window sorts settings by translated name. They're grouped by purpose here.

### Towns and borders

- **Settlement economies** lets towns grow, produce, consume and starve. Land, technology and seasons shape supply. Longer winters call for larger stores. Villages can grow into cities, specialise, suffer blight or hold fairs. Turning this off also hides trade, prosperity and shortage overlays.
- **Territory and borders** makes shared borders worsen rivalries. Factions can found towns on unclaimed land or their own land, outside your colony's reach. Turning it off removes those limits and uses distance for rivalry. Some overlays need it. See [claims](../FAQ.md#how-does-territory-work).
- **New settlements** lets prosperous factions settle land and rebuild ruins. Switching it off stops new expeditions and rulers' settlement offers. Ordinary settlers already travelling finish. Held towns can't send settlers.
- **Frontier expeditions** needs settlement economies, new settlements and world parties. Two scouts seek land 30–80 tiles from home. Settlers may follow. At most four frontier parties travel at once, one per faction. Check the Chronicle for founding or loss. Switching off recalls them and discards reports. In play you change this world only. The main menu sets the default for new worlds. Older settings and saves from before 0.17 may leave it off. Check again after loading.
- **Factions learn new ages** allows advances through prosperity, trade, conquest and teachers. Turn it off to freeze current levels. [Resetting](#looking-after-a-save) is separate.

### Disease and treatment

**Plague in towns** needs *Settlement economies*. Turning it off ends ongoing outbreaks and restores instant plague events. With it on, check **Town** for deaths, people at risk and days left.

- Plague usually lasts 18 days. Outbreaks are twice as likely near your homes after landing. Hunger doubles daily deaths. Lack of medicine doubles them again.
- After three days, a red square with a white bar marks shut gates. Trade medicine and, unless [banned](trade.md#infected-meals), food. Each 40 silver of medicine at market value can save a life. Save at least a third of those who would have died and you may gain 12 goodwill on recovery.
- If deaths would exceed half the starting population, plague ends early. With *Conquest and razing*, the town can fall silent. Capitals, last towns, quest-protected towns and those with maps survive. You can [explore a ruin](history.md#exploring-ruins) once.

A group leaving before closure can carry plague one town farther. You can turn it away. Closing the question sends the group home. Without an answer it leaves after a day. Disabling plague in your scenario skips this question and stops Living World giving travellers plague.

| What you run | Who risks infection at home |
|---|---|
| Living World alone | Talking, tending, operating, feeding, carrying or arresting a sick traveller counts. Hourly checks also count sharing a fully roofed, enclosed room of up to 60 cells. Passing outdoors is safe. Checks at 12 and 24 hours can infect up to a fifth of susceptible colonists combined, rounded to the nearest person. Even a small colony can have one case. Colonists can't pass it on through this system. |
| Contagion | Contagion handles spread in place of those two checks. Even groups from healthy towns can carry plague. It can spread outdoors and before symptoms, even with the scenario incident disabled. |
| Contact Tracing | Sick travellers can still arrive. Contact Tracing handles spread, including between colonists. A separate sickroom helps. Carers remain at risk. |

**Patients from sick towns** appears with Hospital. An open hospital accepting plague with a spare bed can receive patients from nearby friendly or neutral towns, even through shut gates. Each town can send one patient every two days, up to four per outbreak across your homes.

Patients carry the same risks as sick travellers. Each patient returning cured can save one life during the outbreak. The town records deaths. Visitors may thank you. Hospital handles goodwill. Even with this switch off, nonhostile patients and visitors leave each other alone until patients leave the map, including after dismissal. Patients don't block arrivals. Raiders and manhunters remain dangerous.

**Anomaly in towns** appears with Anomaly and needs *Plague in towns* and storyteller Anomaly content. [Infected meals](trade.md#infected-meals) can cause outbreaks and travellers can carry infection back. With major threats, [the dead can walk](history.md#when-the-dead-walk). These risks end with the monolith story.

Turning it off clears pending town infections, related closures, food bans and pending swarms. Existing infections in people, walking dead, goodwill losses, grudges and ordinary plague remain.

**Drugs sold to a town can hook it** needs settlement economies. Hard drugs can [cause addiction](trade.md#hard-drugs-and-medicine). Switching it off prevents new cases and suspends the effects. Towns remember existing cases.

### War and defence

- **Faction diplomacy** lets factions ally, declare war and make peace.
- **Warfare between factions** sends bands against enemy towns.
- **Conquest and razing** allows capture, destruction, [rebellions and splits](rulers.md#splits-rebellions-successions-and-restored-peoples). Factions can disappear. Existing breakaway colours and settlement preferences survive a switch off.
- **Hold conquered towns** lets you keep up to six [free towns](rulers.md#tributaries-and-holding-conquered-towns). Turning it off suspends new holdings, tribute and tribute-driven unrest. Existing towns can still fall.
- **Wars to take back lost towns** makes founders seek lost towns, including yours. Claims sour relations and influence rulers' vows, war declarations and targets.
- **Hire war bands** needs faction diplomacy, world parties and warfare. [Hire a band](wars.md#sending-an-envoy) against a mutual enemy. Switching off returns silver for unanswered hires. Bands already marching still fight.
- **Arms to the front** lets trade strengthen a town at war. Enemies may object. Turning it off stops new deals counting and suspends earlier benefits.
- **Sieges and relief** lets bands camp and drain supplies. Your caravan can [break a siege](wars.md#sieges). Switching off stops the drain and new sieges. Existing camps can still storm.
- **Animals, insects and mechanoids attack towns** follows scenario and difficulty limits, including major threats. After 15 days you can [help against animals](wars.md#joining-the-defence). Switching off cancels ongoing attacks without a result, once your people leave if present.
- **How often towns are attacked** ranges from 0.5× to 4× in half steps. At 1× expect one or two attacks a year among three or more nearby towns. Hover for estimates. The interval before a town can face another attack falls from 60 days at 1× to 15 at 4×. Changes start next day.
- **Bandit camp frequency** adjusts launch chances and limits from 0× to 3× in quarter steps. At 1× allow two near colonies and six worldwide. The first overdue nearby camp can use a reserved slot. At 0× camps go home. [Tolls](wars.md#bandit-camps) need major threats. Storyteller raids keep their schedule.
- **Town maps follow the world** matches map size, defenders, loot and damage to local conditions. Quest towns keep normal maps. Switching off affects future maps only.
- **Friends inside the walls** needs *Town maps follow the world*. [Freed captives](wars.md#taking-and-holding-towns) can weaken defences when you attack.
- **Hostages** lets important adult prisoners divert raids and attract peace offers, ransoms and rescue attempts. It doesn't control [your kidnapped colonists](wars.md#kidnapped-colonists).
- **Bounties** needs *Notable people*. After 15 days a faction may pay for an enemy warlord dead or alive.

### Travel, people and trade

- **Parties on the world map** lets groups travel visibly. It also [favours neighbours](trade.md#neighbours-come-first) for visits. Hospitality picks its guests. Turning this off leaves your own caravans travelling and restores normal raid arrivals.
- **Raids come from real settlements** needs world parties. You can see and intercept walking raids. [Exceptions](wars.md#raids-on-your-colony) include drop pods and quests.
- **Military aid from real towns** draws reinforcements from a nearby ally's garrison. Hover for share and range. Turn off for ordinary aid.
- **Requested caravans walk from a town** needs world parties. Pick a town when requesting a trader. Turning this off restores ordinary requests.
- **Arrivals wait out a quarrel** lets [arriving groups](trade.md#waiting-for-a-visit) wait up to a day outside. Turn off for immediate entry. Hospitality keeps its own question.
- **Notable people** tracks returning merchants, warlords, family and [familiar faces](history.md#people-from-a-town). Several visits and orders depend on it.
- **Colonists abroad** needs faction diplomacy and world parties. Send someone to teach, learn or defend home. Switching off lets existing journeys finish.
- **Return the war dead** needs notable people. You can return bodies by caravan. [Kin and couriers](trade.md#couriers-returning-the-war-dead) also need world parties.
- **Dynamic market prices** links prices and some trader stock to local supply. Deals change stores. New [pleas for goods](trade.md#a-town-asks-for-help) need it.
- **Trade requests read the world** needs settlement economies. Requests favour nearby shortages. Turn off for ordinary trade quests.
- **Orders from visiting merchants** needs notable people and settlement economies. Turning off cancels purchases and returns reserved goods. You can still [offer your own goods](trade.md#merchants-at-your-door).
- **Roads** lets towns and caravans build roads. Turning off stops your current road work and keeps finished roads.
- **Road contracts** needs roads and settlement economies. Busy trading partners can [pay you to join their towns](trade.md#roads).

## Expansions

These rows need the named DLC. Their stored choices survive when inactive.

- **Faiths spread between towns** needs Ideology outside classic mode. Trade, neighbours and conquest change local faiths, unrest and relations. Switching off preserves the mix.
- **Your ideoligion spreads** also needs the previous setting. [Returning converts](rulers.md#your-ideoligion-in-their-towns) can influence a town. Turning off pauses preaching and stops new arrivals counting.
- **Peoples of the towns** needs Biotech. Faction and neighbours shape each town's xenotypes. Guards, visitors, traders and raiders reflect the mix at unchanged raid strength. Switching off preserves the mix.
- **The land recovers** needs Biotech. Polluted land slowly heals, in existing games too. **To keep your world as it is,** turn this off from the main menu before you load the save, or while the game is still paused after loading. Turning it off later stops the recovery but doesn't bring pollution back. Is the row grey, without a checkbox? Then World Pollution Decay handles recovery, and you change it in that mod's settings.

### Pollution

With *Peoples of the towns* and settlement economies, a rise of more than five percentage points cuts food production and raises plague risk. The baseline is the first reading or a later low. From 20 points above it, plague reports mention pollution. Towns with at least half Wasters are exempt.

Warm, wet tiles recover fastest. Each loses a share of pollution above 10%. A fully polluted tile can fall below 25% in about five years in rainforest, ten in temperate forest and forty in tundra. Scarlands and naturally polluted sites such as toxic lakes keep at least 20% if already that dirty.

Tiles with open maps, including home, stay untouched. With *Peoples of the towns*, a town where at least half the people are Wasters keeps its pollution. So do the tiles next to it. Recovering towns regain harvests. Fresh waste can hurt again. Select a tile and check its report or **Terrain** for the percentage.

## News

- **World news letters** offers *off (chronicle only)*, *digest* (default) or *separate letters for selected events*. Turning it off stops invitations to take sides between neighbours. [Free towns you hold](wars.md#choosing-a-side-in-a-war) can still ask for help. [Following](history.md#letters-digests-and-following) can bring important items sooner.
- **Digest every … days** sets a 1–15 day interval, default 5. At one day it reads **Digest every day**. A digest carries up to six items.
- **World map overlay** selects one mode. Choose off, borders (default), war fronts, trade, prosperity, shortages overall or by good, faiths with Ideology, or [Groups on the move](movement.md). Hover over disabled modes for requirements. The world map has the same menu.
- **Map detail** sets destination lines to *current* (all known), *quiet* (none) or *colony-focused* (stopped or heading nearby). **Reset map detail** restores current. Counts and news stay unchanged.
- **Group relation marks** offers badges (default), signs, underlines or off. The adjacent map button toggles your last style.
- **Reset legend position** appears after moving or resizing a legend. It resets all of them.

## Scale

### Danger and time

- **Danger from the world** defaults to *standard*. With major threats on, expect possible tribute demands, reprisals and hostage rescues. Advanced factions can equip raiders better, dread warlords bring extra fighters and a ruler's oath stiffens morale.
- Choose *as vanilla* to remove those additions. This withdraws demands and cancels pending reprisals and rescues. Turning off major threats also cancels those demands and raids. Bands already marching continue. Storyteller raids can still march with warlords or avengers. Road encounters and camps have separate rules.
- **World pace** changes growth, trade and wars from 25% to 300% in 5% steps. Default 100%.

### New worlds

- **History before landing** sets 0–100 years, default 30. Zero skips it. Longer histories and larger worlds take longer. Development mode accepts up to 550. With that mode off, higher values stay stored but new worlds use 100.
- **Generate the history while choosing the landing site** starts on. Turn off to run history after landing without a replay.
- **History time-lapse** needs generation on the site screen. Light replays key events by default. Full records all events but falls back to Light on slow redraws. Off shows only progress. See [replay controls](history.md#time-lapse-and-skip).
- **Years between redraws (Light)** runs from 1–50, default 5. Short histories redraw more often to give about eight views.
- **Show the estimated time remaining** starts on and adds a time estimate beside the progress bar.

### Traffic and travel times

- **Party limit** counts all Living World groups. At the default 40, peaceful launches stop at 24 to reserve space for other parties. New town shipments then resolve immediately. Trips to and from your colony can exceed the cap up to five times its value. Zero stops launches and restores direct raids. In play the row shows the live count. The slider reaches 300 in steps of five above 60. You can type up to 5,000. Values above 300 are experimental and may slow play.
- **World traffic** adjusts merchants and travellers between towns. Choose quiet (½×), normal (1×), busy (2×, default) or bustling (3×). The factor changes merchant chances and visitor attempts. Trade credit scales down at busier levels to moderate goodwill and learning. Busy and bustling extend reach by six tiles along finished roads. War bands, envoys, settlers and prehistory keep their rates.
- **Towns send travellers to each other** needs world parties and settlement economies. Travellers and pilgrims visit friendly neighbours and may [stop again](movement.md#tips). Up to four visits per faction pair per quadrum can add 0.4 goodwill each while below 40. Pilgrims can spread faith. Turning off still lets visitors return home.
- **War bands reach you within … hours at most** sets planned travel for marching raids to 6–120 hours, default 48. Distant bands speed up.
- **Planned merchant travel limit in hours, excluding stops** also ranges from 6–120, default 48. It covers visiting traders and visitors. Waiting outside or pausing to trade can add time.

## Experimental

The first two start off. Turning them on reveals records gathered while hidden.

- **Robbery reports on followed towns** covers nearby robberies in the past seven days while you followed the town.
- **Dated road history rows** shows the last three dated rows in **Town**. Goods delivered and merchants arriving are counted separately.
- **Visitor recollections** starts on. Visitors may thank you for something you did in the last 30 days, once per deed. It can be lifting a siege, returning the dead, freeing a prisoner, filling a plea, saving plague patients or finishing a road contract. Inspect visitors for the account. Thanks stop on a change of owner. The first colonist thanked in conversation gains mood and opinion for five days. Turning off stops new thanks and effects.

## Diagnostics

Find both switches under *Experimental*. Both start off.

- **Performance log** starts immediately. The path appears below it. Each game day adds real seconds, average tick and frame costs and time in Living World, map components, Spaceports and Hospitality to `<save data folder>/LivingWorld/perf-<date>.csv`. Attach it when reporting lag. To stop logging, untick it and restart.
- **Record runtime compatibility diagnostics** helps with trouble between Living World and another mod, such as ButterPlusPlus. Turn it on only if someone asks you for a compatibility trace.

**To collect a trace if asked:**

1. Save under a new name, so your real save stays untouched. Turn on **Record runtime compatibility diagnostics** and **Performance log**, then restart RimWorld and load the copy.
2. Play one day at normal speed and one at maximum speed. Leave the world map open for one of them.
3. Save the copy. Note the file path and the status shown under the setting, then quit RimWorld.
4. Send the `runtime-compat-….csv` file from that path with the status, your mod list and the first error you saw. Turn both settings off and restart.

**Write a report** saves versions, mod IDs, changed settings, world counts and recognised error types and methods. It omits paths, username, save, colony and personal names. It can name towns or factions skipped during history and their source mod. Windows opens the folder. Otherwise copy the path shown. Nothing is sent.

## Looking after a save

These buttons affect the open game only.

- **Prepare this save for removing the mod** ends contracts, disbands parties and stops the simulation. [Back up and follow the removal steps](../../README.md#upgrading-or-removing-the-mod). If it stops, [keep the mod enabled](../FAQ.md#what-if-preparation-stops).
- **Switch Living World back on for this save** resumes the prepared state. Cancelled deals and lost memories stay gone.
- **Reset faction tech levels** is permanent. Back up your save first. Every faction returns to its starting technology and loses progress towards the next age. Towns that can no longer feed everyone shrink immediately. New factions and breakaways still exist. To prevent further advances, turn off *Factions learn new ages*.

If records become invalid or run out of space, the simulation pauses with a message. You can keep playing and saving, load an earlier save or prepare for removal.
