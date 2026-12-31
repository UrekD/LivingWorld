# Living World settings

Open it from the mods menu: **Mod settings** next to *Living World*. The window has two columns and scrolls.
A **Search settings** box at the top filters the window as you type: matching rows stay, the rest go; *clear*
removes the filter. If another setting is needed, the row tells you which one and shows your saved choice.
Settings apply to all your saves. The buttons under [Looking after a save](#looking-after-a-save)
affect just the game you have open. History before landing only changes new worlds.

Under the search box, a **Glossary** button opens a window explaining the mod's numbers and terms — renown,
goodwill, unrest, local scarcity, prosperity and strength — in plain words.

If a mod Living World cannot work with is active, its name appears in red at the top of the window (and a letter
names them; the letter arrives once per list of conflicting mods and comes again if the list changes).
Nothing is switched off for you.

## World simulation

These switches start on in a fresh installation. You can turn off individual parts of the simulation.

- **Settlement economies** — Towns grow, produce and consume goods, and starve or prosper. Turning this off
  also hides the trade, prosperity and shortage overlays.
- **Plague in towns** — Needs *Settlement economies*. Plague usually lasts 18 days. Outbreaks are twice
  as likely near your colonies after landing. Hunger doubles the daily toll. Without medicine it doubles again.
  Turning this off ends outbreaks in towns and restores instant plagues there.
  The **Town** tab counts the dead, those still at risk and the days left.
  After three days the gates shut and a red sign with a white bar marks the town on the world map. You can
  still trade medicine. Food trade stays open unless
  [infected meals](trade.md#infected-meals) have led to a ban. Medicine worth 40 silver at market can save a life.
  Plague patients come first. If the town recovers and you saved at least a third of those who would have
  died, you can earn 12 goodwill.
  The outbreak ends early if deaths would pass half the town's starting population. With *Conquest and razing*
  on, the town then falls silent. Capitals, last towns, towns with a map and towns protected by a quest
  survive. You can [explore the ruins](history.md#towns-and-places-remember-you) once.
  A group that left before the gates shut can take plague one town farther. You can turn them away. Disabling plague in the scenario skips the question and stops Living World from giving travellers plague. Closing the question sends them home. They leave after a day without an answer.
  - **With Contagion**, that mod decides how plague spreads in your colony. Living World skips its checks at 12 and 24 hours. Travellers can spread it outdoors and before they look sick. Even a group from a healthy town can carry plague. Disabling the plague incident in your scenario does not stop Contagion from spreading it.
  - **With Contact Tracing**, travellers can still arrive with plague. Contact Tracing handles the spread, so Living World skips its checks at 12 and 24 hours. Colonists can catch plague and pass it on to each other. Treating sick people in a room of their own helps, though carers are still at risk.
  - **Without either mod**, only people who meet a sick traveller risk catching plague from the group. Talking, tending, operating, feeding, carrying and arresting count. Once an hour, anyone sharing a fully roofed, enclosed room of up to 60 cells with a sick traveller also counts. Passing close by outdoors is safe.
    If a sick traveller is still here after 12 hours, the first cases can appear. A second check at 24 hours covers later contacts. The two checks together can affect up to one in five susceptible colonists, rounded to the nearest person. Even a small colony can have one case. Your colonists cannot pass it to each other.
- **Anomaly in towns** — Shown only with Anomaly. Starts on and needs *Plague in towns* and Anomaly
  content in the storyteller settings. [Infected meals](trade.md#infected-meals) can cause an outbreak.
  Travellers can bring the infection back. With major threats on, [the dead can walk](history.md#when-the-dead-walk)
  in silent towns and reach your colony. These risks end when the monolith story ends.
  Turning this off clears pending infections in towns, opens gates shut by these outbreaks, lifts food
  bans and cancels pending swarms. Existing infections in people and the dead already walking stay.
  You keep any goodwill loss or grudge already incurred. Plague still follows the rules above.
- **Patients from sick towns** — On by default with Hospital. A friendly or neutral town nearby can send a plague patient when your hospital is open, has a free bed and accepts plague. Patients are the only people the town lets out once the gates shut. Each town can send one patient every two days, up to four per outbreak across all your colonies.
  The same rules apply to patients as to sick travellers, including with Contagion or Contact Tracing. A colonist who tends a patient can catch plague. Each patient who goes home cured can save one life in the ongoing outbreak. Visitors may thank you later. The town records deaths in its story. Hospital handles goodwill.
  Even with this switch off, patients and visitors who are at peace with your colony leave each other alone. Patients never make visitors wait outside. This lasts until the patient leaves the map, even after dismissal. Raiders and manhunters are still dangerous.
- **Faction diplomacy** — Factions form alliances, declare war and make peace with each other.
- **Warfare between factions** — Factions at war send war bands against each other's settlements.
- **Conquest and razing** — Settlements can be captured or destroyed, and factions can be wiped out.
- **Hold conquered towns** — When your people win an assault on a town, you may hold it as a free town allied to
  you instead of razing it. It pays you tribute (you set the rate) and may rise against you if pressed too hard.
  While it is at war you are asked whether to stand with it, and when a war band marches on it you may pay for
  defenders. Switching this off stops new holdings. Towns you already hold pay nothing and do not rise,
  but you can still lose one if its people fall or turn against you. See [free towns](rulers.md#tributaries-holding-conquered-towns).
- **Hire war bands** — Pay a faction at peace with you to attack a town of a common enemy. The target's
  gates must be open. Needs *Faction diplomacy*, *Parties on the world map* and *Warfare between factions*.
  Off: a hire whose envoy has not answered yet comes to nothing (the silver comes home); a band already marching
  still fights.
- **Arms to the front** — A town at war can put weapons you sell or give it towards its defence. Medicine
  counts at half value after plague treatment. Its enemies may hold it against you. Turning this off stops
  new sales from counting and puts the benefit of past sales on hold.
- **Drugs sold to a town can hook it** — Needs *Settlement economies*. Selling or giving a town hard drugs
  can cause [an epidemic](trade.md#hard-drugs-and-medicine). Turning this off stops new addictions and
  suspends the effects of existing ones. The town remembers how many people were hooked.
- **Sieges and relief** — A war band that reaches a village, town or city camps before its walls for a day or two
  before it storms, and the town eats into its food meanwhile. A caravan of yours can attack the camp and break
  the band. You are told when an enemy marches on a friend's town near you, or on a town or faction you follow.
  Off: bands storm when they arrive, as before.
- **Animals, insects and mechanoids attack towns** — Maddened animals, insects and mechanoids attack other towns too.
  You are told when it concerns a town you care about, and against animals a caravan can
  [join the defence](wars.md#joining-the-defence). The first 15 days are free of them. Off: no new attack starts, and one under way ends
  without a result; if your people are in the town, once they have left it.
- **How often towns are attacked** (slider, 0.5–4×) — 1× means one or two attacks a year among three or more towns near you. The tip names
  the number for the chosen step. A change counts from the next day on.
- **Bandit camp frequency** (slider, 0–3×) — Bandits from a pirate town camp on a tile near a colony or a road, stop
  a travelling merchant that enters it, and can be attacked by a caravan. With major threats on, they can
  ask your caravans for a [toll](wars.md#bandit-camps) after the first 15 days. The slider sets how often camps
  launch and how many may exist; the tip shows the limits at the chosen value. At 0 there are no camps, and those
  standing go home. Vanilla storyteller raids use their own schedule and are unaffected.
- **Wars to take back lost towns** — A faction that lost towns it founded wants them back from whoever holds
  them now, including a town you hold as a free town. Relations sour, rulers vow to take them back, wars are
  declared for their return, and war bands prefer those towns. This changes how the world's history unfolds.
- **New settlements** — Prosperous factions send settlers to found new settlements.
- **Frontier expeditions** — Two scouts look for land 30–80 tiles from home. If they return with good
  news, a settler column can follow. Watch both parties on the map and read about the new town in the
  Chronicle. A column can also be lost on the way, and the Chronicle tells you that too.
  This needs settlement economies, new settlements and parties on the world map. Turning off
  frontier expeditions calls the parties home and discards their reports. In a game you change this
  world only. At the main menu you set the default for new worlds. After an update from before 0.17
  it is off in a running save, unless you had it on. Turn it on inside your loaded game. Older settings
  may also leave it off for new worlds.
- **Factions learn new ages** — Factions can rise above their kind's tech level through prosperity, trade, taking
  advanced towns and colonists who teach them. Off freezes them where they are: ages already learned stay in
  effect, none is gained. See *Reset faction tech levels* below.
- **Parties on the world map** — The merchants, war bands, settlers, envoys and similar groups the mod sends out
  travel visibly across the world map. Off: those groups stop travelling and the storyteller's raids arrive the
  vanilla way; caravans you control still travel the map as usual. While this is on, visitors and traders also
  [come from friendly neighbours more often](trade.md#neighbours-come-first). Hospitality chooses its own guests.
- **Raids come from real settlements** — A raid arriving on foot can march from an enemy town.
  You get a warning and can meet the band on the way. Quest raids and drop pods arrive as usual.
  Needs *Parties on the world map*.
- **Military aid from real towns** — An ally answers a call for military aid (and sends its own reinforcements)
  from one of its towns near you, with at most a share of that town's garrison and never its last defenders (the
  tip shows the share and the reach). The town is weaker until its fighters return, and those who fall do not.
  A held town's levy stirs unrest. Off: vanilla aid.
- **Requested caravans walk from a town** — When you request a trade caravan, you pick which town sends it, and
  it walks to you with that town's goods. Needs *Parties on the world map*. Turn it off for vanilla requests.
- **Arrivals wait out a quarrel** — Merchants or visitors who reach your colony while a group of their enemies is
  on your map wait nearby for up to a day, or go home if you send them away. Off: they come in at once.
  Hospitality's guests keep Hospitality's own question.
- **Dynamic market prices** — Prices follow each town's supply and demand. Deals change its stores.
  Towns need this on to make new pleas for goods.
- **Notable people** — Leaders, warlords and merchants with their own history, who come back to your colony.
- **Trade requests read the world** — Special trade requests come mostly from nearby towns that are short of
  something, and ask for what they lack. Filling one restocks that town and raises your name there. Off: vanilla
  trade requests. Needs *Settlement economies*.
- **Orders from visiting merchants** — A merchant who visits your colony can bring cloth, components or medicine
  from their town's spare stores on a later visit, at a premium paid when the goods arrive. Off: no new orders;
  open ones are called off and the goods go back to the town. Needs *Notable people* and *Settlement economies*.
- **Territory and borders** — Settlements claim the land around them. Factions whose lands touch grow rivalrous
  faster, new towns are only founded on free or their own land, and nobody settles inside your colony's reach.
  Off: the older rivalry by distance alone, and founding anywhere. Several world map overlays need this on.
- **Roads** — Towns that trade a lot build roads between them (neglected roads can decay if builders or endpoints
  disappear or turn hostile), and your caravans can build roads. A road joins your colony to the towns along it:
  their merchants and visitors come more often and think better of you. Switching this off keeps the built roads
  and stops any road your caravans are still building.
- **Road contracts** — Towns near your colony that trade a lot but cannot build a road may offer your colony
  silver to build it for them. Needs *Roads* and the economy. At most one offer is open at a time, and offers
  come at least 30 days apart, none in your first 15 days.
- **Town maps follow the world** — When you attack a town, its map reflects the town's state in the simulation:
  bigger towns have larger grounds, defenders follow how full its garrison is, and loot follows its wealth. Quest
  settlements keep vanilla maps. Off: vanilla maps; maps already generated stay as they are.
- **Friends inside the walls** — Captives you set free who live in a hostile town keep part of its defence away
  from the gate when you attack it. Needs *Town maps follow the world*. Colonists with family or a home
  in a town you attack take it hard.
- **Hostages** — A captive warlord, ruler or close relative of a ruler can divert raids from their town
  to another town if one can send them. Their people may offer ransom or peace for their return.
  Rescue raids need *standard* danger and major threats on.
  One hostage per faction counts. This switch has no effect on [kidnapped colonists](wars.md#kidnapped-colonists).
- **Colonists abroad** — Send a colonist to teach at a friendly town that knows less (goodwill and fame) or to
  learn at one that knows more (skill). A colonist whose home town is attacked, by a war band or by animals, insects or
  mechanoids, may ask to go and defend it.
  Needs *Faction diplomacy* and *Parties on the world map*.
- **Bounties** — A faction at war may put a price on a named warlord of its enemy who threatens you: kill them,
  or take them alive and hand them over, and it pays. A town's warlord rides out with one of its war bands at a
  time, and the band shows who leads it. Needs *Notable people*. No price is offered in your first 15 days.
- **Return the war dead** — With *Notable people* on, a faction may ask you to bring home the body of
  someone you knew. You can take it yourself. Kin and [couriers](trade.md#couriers-returning-the-war-dead)
  also need *Parties on the world map*. Returning the body can prevent a revenge raid before it sets out.

## Expansions

Settings that need an official expansion (DLC). Without the DLC the row is greyed out and says which one it needs.

- **Faiths spread between towns** (needs Ideology, and not classic mode) — Every town has a mix of ideologies.
  Its rulers' faith pulls on it, neighbouring towns and trade bring other faiths in, and conquerors leave theirs
  behind. A town whose people mostly follow another faith than their rulers' is restless, and the faiths of two
  factions change how they feel about each other. See it in the faiths world overlay, on each town and on the
  Factions page. The data stays when this is switched off.
- **Your ideoligion spreads** (needs Ideology, not classic mode, and *Faiths spread between towns*) — People you
  converted, and colonists who go to live in a town, win a few people over there. Rulers of another faith may forbid
  it unless you hold the town. See [Your ideoligion in their towns](rulers.md#your-ideoligion-in-their-towns).
  Switched off, nobody new counts and those who still preach wait.
- **Peoples of the towns** (needs Biotech) — Every town has a mix of xenotypes, seeded from what its faction's
  people are and its neighbours. Raiders, guards, traders and visitors from a town are its people, at the same
  raid strength. The mix stays when this is switched off. With *Settlement economies* on, a rise in pollution
  of more than five percentage points above the level first recorded at the town cuts food production and
  makes plague likelier. Towns where at least half the people are Wasters are spared these effects.
  If the rise reaches 20 points, the Chronicle mentions pollution when a plague starts there.

## News

How much of the world's news reaches you, and what the world map shows.

- **World news letters** — A button that opens a menu of the three modes; the current one is ticked:
  - **off (chronicle only)** — no letters; the news is still recorded in the Chronicle.
  - **digest** (default) — up to six items per letter, most relevant first. News about things you
    follow can arrive as its own letter sooner.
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
  *colony-focused* draws it only for groups that have stopped or head somewhere near your colonies. Display only — it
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
  games are affected. In development mode you can enter up to 550 years.
- **Generate the history while choosing the landing site** (default on) — The site is chosen knowing the wars, ruins,
  borders, roads and rulers. Off: the history runs after the colony lands.
- **History time-lapse** (off, light or full; default light; only with *Generate the history while
  choosing the landing site*) — The borders change on the map while the history generates, then the recorded events
  replay on it. You can pause the replay and step back and forward. Light keeps the key events; full replays all of them
  and falls back to light when the map redraws slowly. Off shows a progress window only.
- **Years between redraws (Light)** (1–50, default 5) — For the light time-lapse. A short history redraws more often, at
  least about eight times.
- **Show the estimated time remaining** (default on) — The time left, next to the progress bar while the history
  generates.
- **Parties on the map at most** (default 40) — The limit on groups Living World sends out. The slider goes
  from 0 to 300 in steps of 5 above 60. You can type up to 5,000. Values above 300 are experimental and may
  slow the game. At 0 nothing sets out and raids arrive the vanilla way. During play the label also shows
  how many are out now. Some places are kept for war bands, settlers and envoys. What comes to your colony or
  leaves it does not wait for a free place, up to five times the limit.
- **World traffic** — How often towns send merchants and travellers to one another. Choose *quiet* (½×),
  *normal* (1×), *busy* (2×, the default) or *bustling* (3×). War bands, envoys, settlers and history
  generation are unaffected.
- **Towns send travellers to each other** — Friendly towns send small groups of travellers and pilgrims to one
  another. They are seen on the world map and only nudge goodwill a little. Needs *Parties on the world map* and
  the economy simulation. This also lets groups [stop at another town](movement.md#tips) on the way home.
- **World pace** (slider, 25%–300% in steps of 5%, default 100%) — How fast the world changes: growth, trade,
  wars.
- **War bands reach you within … hours at most** (slider, 6–120, default 48) — Distant war bands force-march so a
  raid never takes longer than this to arrive. Only matters with *Raids come from real settlements*.
- **Planned merchant travel limit in hours, excluding stops** (slider, 6–120, default 48) — The planned travel
  time of merchant caravans is capped at this.

## Experimental

Robbery reports and dated road history start off. You can turn them on later to see what the towns have recorded.

- **Robbery reports on followed towns** — A followed town remembers robberies near your colony over the last seven days.
- **Dated road history rows** — The Town tab separates goods actually delivered along its roads from
  merchants who merely arrived there.
- **Visitor recollections** (on by default) — A visitor may thank you on arrival for the latest help you gave
  their town in the last 30 days. Breaking a siege, returning the dead, freeing a prisoner, filling a plea,
  saving lives during plague and completing a road contract for the town all count. Inspect a visitor to read the account.
  Thanks come once per deed and stop if the town changes hands. The first colonist thanked in conversation
  feels better and likes the visitor more for five days. Turning this off stops new thanks and their effects.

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
and the names of saves, colonies and people. If an error left a town or a people out of the generated history, it names them and
the mod they come from. Windows opens the folder. On Linux and macOS, or if opening the folder fails, a window shows the full file path. You can select and copy it. Nothing is sent.

## Looking after a save

Buttons at the bottom of the window, shown while a game is running.

- **Prepare this save for removing the mod** — Disbands Living World's parties, ends open deals and removes
  its letters, memories and social log entries. Wait for confirmation that Living World is off, then save.
  If your people are helping a town against animals, bring them out of it first: until then the save cannot be prepared.
  If preparation stops, [keep the mod enabled](../FAQ.md#what-if-preparation-stops).
- **Switch Living World back on for this save** — Restarts the simulation in a prepared save. It cannot
  bring back lost memories or cancelled deals.
- **Reset faction tech levels** — After a confirmation, sets every faction back to its kind's tech level and
  clears its progress toward the next age. Towns that grew on the higher level are brought down at once. Factions
  that split off to keep the old ways, and new peoples, stay as they are. This does not change the *Factions learn
  new ages* setting. This save only, and it cannot be undone.
- If the save's record data ever becomes invalid or exhausted, Living World pauses its simulation in that save and
  says so: you can keep playing and saving, restore an earlier save, or prepare the save for removing the mod.

See also: the [FAQ](../FAQ.md) for questions players have asked.
