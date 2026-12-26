# Changelog

All notable changes to Living World are listed here. Format: [Keep a Changelog](https://keepachangelog.com/en/1.1.0/);
versions follow [SemVer](https://semver.org/) (minor = feature release, patch = fixes only).

## [0.16.0]

Living World 0.16 lets a sick town shut its gates, recover with your help or fall silent.
Saves from 0.15 load as they are.

### Sickness in towns
- Plague now lasts 18 days. A town short of food or medicine loses more people. Its tab shows how many are still at risk.
- After three days the gates shut. You can still sell or give food and medicine. Visitors remember the lives you saved.
- Travellers can bring plague to the next town or to your door. You can turn them away.
- If more than half the town dies, the rest leave. People you know may come to you. You can explore the empty town once.

### Repairs
- Towns use up the drug doses they count, even with dynamic prices off. You cannot buy those doses back.
- A saved deal containing banned drugs now stops before any goods change hands.
- Selling the same quantity of drugs to a town in several deals on one day now has the same effect as one sale.
- The trade window shows the final number of people affected after treatment and warns when a deal will start a drug ban.
- A town holding a kidnapped colonist now sets the only ransom and deadline for that person.
- Lowering threat scale below 100% no longer lets weaker enemies demand tribute.
- Enemies withdraw tribute demands without taking silver if they can no longer send a reprisal.
- Your envoy can bring back only as much tribute as the faction can pay.
- Only the band sent for a hostage can trigger their escape attempt. The warning gives the odds.
- Two factions can no longer send reprisals to the same home at once. The second waits for the usual eight-day gap.
- With sickness in towns on, plague is twice as likely to start nearby after landing.
- When your scenario disables plague, travellers can enter without bringing it to your colony.
- Once a faction offers its highest ransom for a hostage, it waits 30 days before asking again.
- Bandits ask no toll for the first 15 days of a game.
- A caravan needs passes for at least half your people to get through a bandit camp after a merge.
- Cancelling a gift by drop pod or caravan no longer frees a prisoner you meant to send home.
- Changing languages no longer makes a war you called, an ally's war or a war to win back a town end after thirty quiet days.
- Generating a world's history no longer hides pawns from other mods that reuse the same list.
- Long world histories use less memory for the map replay while showing the same towns and borders.
- An error in another mod during world creation no longer triggers false warnings that Living World had to repair itself.

### Other mods
- Hospitality: guests you turn away at the door no longer pass their plague on to a later group of the same people.
- Empire: when you defeat a town, only Empire asks what to do with it.
- Vehicle Framework: vehicle caravans can no longer be sent into a ruin, where the order was lost on the way.
- Vanilla Outposts Expanded: a guest heir cannot be sent to an outpost.
- Medicine and meals from other mods count as medicine and food in towns even when they sit in a category of their own.
- People and buildings another mod puts on the map of a ruin stay there.
- Heirs follow the age and gender rules of their race, and a ruler without a name no longer stops the succession.

## [0.15.0]

Living World 0.15 lets you bring kidnapped colonists home and tells you where those who leave settle.
Saves from 0.14 load as they are.

### Kidnapped colonists
- When raiders from a town carry off a colonist, a message names the town. Its inspect pane and its story
  name the people of your colony held there.
- After three days the town asks a ransom of 1.2 times the colonist's market value, rounded to the nearest
  50 silver and at least 50. The price stays the same.
- Pay from the letter or from "Open matters" on the Region page. The colonist comes home to the first colony
  that can pay in full.
- You have 42 days from the letter to pay. The town asks once more with 15 days left. If nobody pays,
  the colonist stays in the town as one of its people. Both letters show the time left when opened.
  The countdown pauses while the gates are shut.
- While you have no home on the planet, the town waits to name a price, the time to pay stands still and
  anyone set free waits for a home to come to.
- If the town falls to an enemy of yours or burns down, the captors take the colonist to their nearest
  other town. The price and the time left to pay go with them.
- The colonist goes free if the captors make peace with you, have nowhere left to hold them or lose the
  town to someone who is not your enemy.
- Attack the town yourself and the captive joins your people on the map when the last defenders fall.
  Take them home with the caravan.

### Those who leave
- Colonists you banish or leave behind and those who give up can go home if their town still belongs
  to their people. A message and the Chronicle tell you where they went.
- For up to 30 days visitors from the town may tell your colonists that you cast out one of theirs.
- With "Notable people" on, the People page and the legends you export can tell you where a former
  colonist lives, whether they went home or stayed with their captors.

### The end credits
- When you win, "The world, on this day" adds up to twelve lines to the credits if there are at least
  two things to tell.
- You may hear what became of your colonists' home towns, who still lives away or is held captive, how
  far your name travelled and which towns you held or ruined.
- The credits can name an unsettled feud and a war still being fought, and count the peoples that fell
  before you came and in your time.

## [0.14.0]

Living World 0.14 lets bandits ask your caravans for a toll.
Saves from 0.13 load as they are.

### Bandits on the road
- With major threats on, bandits can stop your caravan one tile before their camp. Pay, refuse and fight
  if you can, or choose "Stop here" for free. Stopping cancels any road job.
- A camp says how many fighters pass free. Select a caravan and the camp can tell you what it would ask
  of that caravan.
- When you send a caravan through camps you can see, a warning gives the first toll you face and how many
  more camps would stop you. You can see it while packing or reforming the caravan too.
- One fighter for every 30 points of the camp's strength is enough to pass free. Adult colonists and
  slaves who can fight count unless they are downed or in a mental break.
- A caravan already on its way when the camp goes up passes free on that journey.

### What the bandits take
- Bandits ask 8 percent of the value of the packs, at least 50 silver and at most 100 plus 4 for each
  point of the camp's strength, rounded to the nearest 10 silver.
- When silver runs short they ask for goods worth a quarter more than the shortfall. You see the list
  before you pay. They spare food, medicine and drugs a traveller depends on.
- If what they would take is worth less than 50 silver, they let you pass.
- Pay once and a caravan where at least half your people have paid can pass that camp both ways for as long
  as it stands. Anyone who attacks the camp loses their pass.
- The Chronicle says what you paid. Attack the camp before the bandits go home and you can win back
  its worth in silver and goods.

## [0.13.0]

Living World 0.13 brings word of what your colony has done for other towns and what a raid cost its home town.
Saves from 0.12 load as they are.

### Visitors remember
- A visitor may thank you on arrival for breaking a siege, sending goods a town asked for, freeing a prisoner,
  bringing the dead home or building a road for the town.
- The town thanks you once for the latest such deed in the last 30 days. If the town changed hands
  since then, no thanks come.
- The first colonist they thank in person feels better and likes the visitor more for five days.
- "Visitor recollections" also lets you read of the deed when you inspect a visitor.
- Travellers just passing through can bring news of their town too. One of them may be a traveller
  your colonists know.
- "War at home" means a hostile band is marching on the town or besieging it, or there was a fight there
  in the last 15 days. Visitors can worry about their town even when the fighting there is over.

### Word from home
- Inspect a colonist or prisoner to see where they came from, if known. The line can name a new owner or
  say the town is gone. It also tells of a recent plague or a drug epidemic at home.
- When a raid that marched from a town costs it part of its garrison, a message says how much it lost,
  how much is left and about how long the town will be weaker.
- When an heir who lived with you goes home and later comes to rule, a message tells you. The ruler's
  line says "was raised with you".

### Finding a town
- The welcome letter names the nearest towns, up to three, how far away they are and how their people
  stand with you. "Open the Chronicle" takes you to the Region page.
- A town's name opens its story on the Settlements and Markets pages, in diplomacy and in a people's
  profile. A town attacked more than once in a war has the same link under "Focus".

## [0.12.0]

Living World 0.12 gives you a quieter start and a choice of how much danger the world adds to raids.
Saves from 0.11 load as they are.

### The first 15 days
- No merchant asks you to fill an order, and nobody offers a road contract or a bounty. You can still
  offer goods and place orders of your own.

### Danger from the world
- The new setting "Danger from the world" starts at "standard". With major threats on, peoples can demand
  tribute, send raids of revenge and come to free a hostage as before.
- Choose "as vanilla" to call off those raids before they set out and withdraw demands for tribute.
  Bands already on the road march on.
- At "as vanilla" raiders get no better weapons from learning a new age, a dread warlord brings no extra
  fighters and a ruler's vow of revenge no longer makes raiders stand their ground longer.
- The storyteller can still send raids from real towns. War bands can still meet your caravans on the road.

### Quieter news
- Only merchants you requested or whose town has an open order with you give word when they set out,
  and only for a journey of at least six hours.
- Other merchants and visitors bound for your colony leave their expected day and hour of arrival in
  the Chronicle. Visitors no longer announce a piece of local news when they arrive.
- "Involving you" on the News page includes those departures, ordinary prisoners you took and the tribute
  your towns paid you.
- The digest carries up to six items.
- Plans for a nearby fair go into the world news. With the digest on, a fair gets its own letter if the
  next issue would come too late.

### Three things gone
- A short message takes the place of the market receipt window after a deal. It tells how much of a plea
  you have filled or which goods the town has more or less of, up to two kinds.
- Visitors no longer have an "Introduce colonist…" command. They still get to know colonists in conversation.
- The separate switch for bandit camps is gone. Set "Bandit camp frequency" to 0× and the camps go home.
  If you had switched them off, the slider starts at 0×.

## [0.11.0]

Living World 0.11 ties the colony to the world's ruling houses and lets you harm or free a town.
Saves from 0.10 load as they are.

### Oaths to a ruling house
- A colonist who holds a title of a people is now sworn to the house that rules it, and a colonist who knows its
  ruler is a friend of the house.
- Nothing is owed for either, and every permit works as before; a letter names the colonists newly sworn.
- A colonist's inspect line says whom they are sworn to and of which houses they are a friend, such as
  "Sworn to stellarch Theophas Choumnos of House Choumnos, whose seat is Silverbrook".
- The tab and the story of the house's seat list the colonists sworn to it and its friends by name.
- When a sworn colonist uses a permit that calls fighters, a message says fighters of the house answered the call.
- When the oath ends, a message says the colonist is no longer sworn to the house.

### Drug epidemics
- Hard drugs you sell or give to a town in the trade window (flake, yayo, go-juice, wake-up) hook some of its
  people: the price tooltip tells you how many a deal will add and at how many trouble and an epidemic start.
- A hooked town works less and grows restless; from an epidemic on, fewer of its people stand guard too.
- At an epidemic the town blames you: goodwill with its people falls, it trades no hard drugs with you until
  the epidemic is over, and a letter says so.
- Plague patients get medicine first. Every 40 silver of medicine left, at market value, cures one addict.
  The tooltip estimates how many the medicine in a deal cures.
- Some of the people who come to you from a hooked town are addicts too; your own colonists from there learn
  of it, get a thought of their own, and visitors from there speak of it.
- The setting "Drugs sold to a town can hook it" switches this; off, sales hook nobody.

### Backing a rising
- In the diplomacy window of a people that lost a town to an occupier, an option reads "Back the rising of <town> (<silver>
  silver)", priced at 1000 silver plus 3 per person of the town.
- It estimates when unrest will reach 60 percent and shows the goodwill at stake. Closed gates can delay the rising.
- Your envoy carries the silver to the town's founders. If the town rises, it returns to them, the occupiers bear a
  grudge and the chronicle says the colony paid for the rising.
- If the occupier would lose its last town by it, the option says so.
- If the town has not risen within the 60 days, the silver is gone and nobody hears of it; if the founders
  cannot take the town back when the envoy arrives, the silver comes home.

### Polluted land
- A town's land polluted since its people settled there feeds them less and makes plague likelier there.
- The town's tab says how much less food it grows; a plague there names the polluted land in the Chronicle.
- Towns whose majority people are Wasters live as if the land were not polluted. Needs the Biotech DLC.

### The guest heir
- A friendly ruling house asks by letter whether its heir may live with the colony for a season: "Welcome
  <heir>" or "Not now"; no answer means no, and nothing is lost.
- The heir joins the colony as one of your own, and riders from the house's town come when the season
  is over. They may leave a little silver in thanks.
- You may send the heir home early at no cost, but the riders leave no gift.
- Deliberate killing, fatal organ harvesting or starvation in captivity can cost 50 goodwill and start a grudge.
  The house mourns other deaths without blaming you.
- An heir who walks off your map goes home to the house.
- When the house loses its ruler, the heir is called home and rules in the ruler's place; a house that has lost
  its town keeps the heir with the colony for good.

### Trade
- Goods you sell to a town or its merchants go into use there: you cannot buy the same goods back in the next deal. What the
  trader had before stays on offer.

## [0.10.0]

Living World 0.10 keeps long histories in balance and gives every ruling house a home and an heir. Saves from 0.9 load as they are.

### Rulers, seats and heirs
- Every ruling house has a town as its seat and a named heir. The page of the seat names both.
- When the ruler dies, the named heir follows. A house that splits away keeps its own heir.
- The People page has a group "Rulers and heirs" with each ruler's people, home town and heir. Heirs you never met stand there too, and
  no longer among the people you know.

### Balance in long histories
- The court of a people spends silver it does not need, so treasuries no longer grow without end.
- Towns that are seldom stormed fall a little easier.
- Peoples that are enemies by birth, such as pirates, no longer count as a declared war. The Wars page tells of their fights, and arms
  deals and bounties take them into account.

### Orders
- A visiting merchant you know by name has one command, "Orders with ...", in place of several. Its menu sells the goods of an open
  order, offers goods you will make and orders goods from the town. When something cannot be done now, the menu says why.
  When the sale is ready, the command reads "Orders (ready)" and the tooltip gives the details.
- Every order letter ends with the same five lines: what is ordered, what it pays, when it is due, how it is filled and what happens if
  it is not.
- Order prices are rounded to 5 silver.

### War parties on the map
- The icon of a war party shows its people: one set for civilised peoples, one for tribes and one for pirates and savages. Each set
  tells a warlord, a war band, a raiding party and returning raiders apart.

### Smaller changes
- The Chronicle opens on the Region page.
- Visitors thank you for good deeds at their home by default. The setting is "Visitor recollections".

## [0.9.0]

Living World 0.9 lets you walk through the past of your world. Saves from 0.8 load as they are.

### Ruins to explore
- A caravan can explore the ruin of a town the world remembers: choose "Explore the ruin" on it, and the caravan enters a map of
  the fallen town when it arrives. Where outlaws may be waiting, the order reads "Explore the ruin (may be defended)".
- The map shows what is left: broken walls, open roofs and no working turrets or traps. After two full years plants can grow in
  the houses. After fifteen years trees can grow there if the biome supports them.
- Up to four kinds of goods lie in the houses. They come from what the town had in store when it fell; in a ruin from an older
  save they follow the people who lived there.
- The town's dead lie in up to six graves near the houses. After five full years some graves may be open and empty.
- One grave can bear a name you know: a ruler who fell with the town, or a colonist's parent who died when it was razed.
- With major threats on, eligible encounters have a one-in-four chance of outlaws defending a house. They need a
  reachable house, a suitable hostile faction and at least one adult colonist able to fight in the caravan.
- A message on entering says whose town it was, who razed it and in which year, and warns you when outlaws are there.
- A ruin can be explored once. When the map closes after a caravan leaves, the Chronicle records the visit and the goods
  carried away. The ruin stays on the world map with a disabled "Already explored" caravan option.
- Select a known ruin to see the town's name in the inspect pane, such as "Ruins of Silverbrook".
- A ruin next to a town, or one that a quest uses, cannot be explored.

### The town page
- A Story button on a town's tab, and on every ruin row of the legends page, opens the story of that place.
- The page tells who held the town, its hard years, its better days, the people you know from there, what passed between the
  town and you, and how the town stands today.
- Events at the same moment and some consecutive events share a line, even among the newest six. A section groups
  older lines by year when at least three remain beyond the newest six and any opening founding line.
- A long list of hard years can count repelled attacks together. Other attacks separated by a famine can stay separate.
- A ruin's story gives its lifetime when the Chronicle records the founding, resettlement or arrival that began it.
- Click a highlighted faction name for its card or a highlighted person's name for the People page. The list of
  colonists from the town is plain text.

### Stops nearby
- Travellers between two towns, and merchants and visitors who leave your colony, often walk on to one more friendly town nearby
  before they go home.
- The group's name and its inspect line say where it goes first, such as "(on to Silverbrook first)".
- Couriers, quest groups and a parent you invited go straight home.
- The stops belong to the setting "Towns send travellers to each other". A group that was on the road before the update makes no
  extra stop.

### Survivors
- When another people razes or captures a town near your colony, up to two people you know from there set out for your colony,
  with up to two others.
- You know a colonist's parent, a prisoner you set free, and a merchant or traveller who came to you or traded with you.
  Warlords and sworn avengers do not come.
- At your colony they wait for up to a day. A letter names them and gives you three answers: take in the people you know, give
  each of them a full meal and send them on, or send them on with nothing. Forbidden meals do not count.
  Feeding them can earn goodwill with the people who take them in.
- The people you take in join the colony when they step onto your map, and keep the fallen town as their home town.
- The others walk on to a friendly town nearby, a town of their own people first, and settle there. When there is none they
  scatter.
- They cannot come in while enemies threaten the colony.
- Only one group is on the road at a time, and a new one sets out 15 days after the last at the earliest.
- When survivors set out, the fall of that town brings no refugee quest as well.
- Survivors need the settings "Notable people" and "Parties on the world map".

### Mourners
- When a colonist who came from a town dies and is buried, two people from that town walk to the grave. A living parent is one
  of them when free to come.
- When they can stay by the grave for about two hours, they leave jade worth about 100 silver beside it.
- A finished visit raises the goodwill of their people by 10. The Chronicle and the grave's inspect line record it.
- They come when the burial is within 15 days of the death, the town is within 40 tiles and its people are not your enemies. One
  visit is under way at a time.
- When there is fighting on your map they wait outside for up to a day.
- When a visit is cut short, a message says why, and no gift is left.
- Mourners need the settings "Parties on the world map", "Notable people" and "Return the war dead".

### Clearer messages about people
- A prisoner from a town who died while you held them is said to have died in your colony's custody, not to have been executed.
  The visitors' thoughts blame the colony and no longer one colonist.
- When a colonist's home town frees itself, the message says the town is free again. It no longer says that the colony helped.
- The letter about a colonist who defended a home town names the people who really attacked, or no attacker when it is not
  known.
- A bounty letter no longer says that a warlord is at home when they are not. Bounties are offered only on warlords who are
  free.
- A colonist who turns back on the way to a home town in danger is told with the reason: the town, or the war band.

### Reporting a problem
- A button at the bottom of the mod settings, "Write a report", writes a text file even at the main menu.
  Windows opens the folder. Otherwise a window shows the full file path for copying.
- The file holds the versions, mod package IDs, changed settings, world counts and error types and methods. It
  leaves out paths, your user name and the names of saves, colonies and people. Nothing is sent.

### Fairer demands
- You have five days to answer a demand for tribute, not two.
- An ally whose request for war you leave unanswered no longer thinks less of you.

### Repairs
- A long town name at the top of a town's tab is cut short with a tooltip, so it no longer runs under the buttons.

## [0.8.0]

Versions 0.6 and 0.7 were never released. Everything from them is part of 0.8.

Living World 0.8 gives your world a past. Saves from 0.5 load as they are. Only a new world lives through thirty years of history before you arrive.

### A world with a history
- A new world now lives through thirty years before you land instead of two, so it starts with ruins, named wars, fallen peoples and rulers in the second generation; generation takes a few seconds longer.
- While the past is generated the borders change on the world map, and afterwards the recorded events replay on the map until you skip the replay.
- The same world seed with the same settings now gives the same history.

### Wars and their endings
- A war in which a town changed hands, or that lasted three years or more, is named after what happened and the year it began, such as "The War for Silverbrook (5503)".
- The news of a war's end says which towns fell and how long the war lasted, or whose envoy brought the peace.
- A war that never fought a battle ends in peace after thirty days.
- The Region page opens with the state of the world: how many towns go hungry, the longest war by its name, and which peoples are in a dark age; in a quiet world one line says so.
- A war you sent arms into shows what became of the town you armed: attacks driven off, plundered or captured.
- The wars a breakaway takes over from its former rulers say so, instead of "reasons of its own".

### People you know
- A faction's card lists its known people — the merchants, warlords and travellers it has — with their role, home town and the day they last came to your colony; a name opens them on the People page.
- News about a town names the colonists who come from there, such as "(home of Ann and Bob)".
- When a caravan comes home after five days or more, quiet messages tell of up to two important events elsewhere that no letter told you about.
- A prisoner you set free remembers the colonists they liked, and greets them when they come back with visitors.
- A recruited prisoner comes from the town that was named when you captured them.

### Contracts and couriers
- Offer goods to a named merchant: you agree a fixed price for something your colony will make, and the merchant buys it on a later visit or takes it by caravan.
- When a merchant's town is conquered or destroyed while you make goods for them, a message says that the deal is off.
- A colonist you hired out who turns back because the town changed hands, or is gone, now sends word.
- A booked courier trip holds while the trader's party fights, wanders off or loses members; the others leave without them if they can still carry the body.
- Merchants no longer take rotten goods from your colony for an order.

### The map and the pages
- Packing help in the Form Caravan window counts the goods you have that the chosen town pays well for.
- Small raids march as raiding parties with their own look, letter and legend row.
- The news page's filters sit behind three chips — Everything, Notable and Involving you — each showing how many entries it would show, and same-day repulses of one faction group into a single counted row.
- A town's tab keeps three summary lines at the top and folds the rest into a Market and a History & people group you open as needed.
- The legends filters sit behind one button that counts what is filtered; a deed earned together is one entry naming every participant.
- Lines in a faction's card link what they name: a faction opens its card, a town jumps the map to it, a war opens the Wars page; a click on a Relations row opens that faction's card.
- The movement legend starts folded with a key button, and a one-line strip names the friendly and enemy marks while any are on screen.
- A new world starts with a short welcome letter with buttons to open the Chronicle and the world map.

### Comfort
- Letters say who asks for what, until when, and what a no costs in goodwill; the results of your fights and deals stay in the history.
- A Glossary button explains the mod's numbers and terms.
- Four settings rows — world news letters, map detail, group relation marks, world traffic — open a menu listing every choice with the current one ticked.
- One letter per feud: when a warlord falls at your colony's hands, one letter covers the death and the feud it starts.
- At most two avengers hunt any one colonist.
- Fewer repeated messages: the road-contract message fires once per open contract, and the raiders' morale message at most once per faction per day.

### Repairs
- Pirates and other peoples hostile to everyone no longer split into wars that could never end; such a war in your save closes by itself, and the raids go on.
- In a world with many peoples a breakaway gets its own colour: there are eight more spare colours.
- Factions no longer send peace envoys to an enemy the game never lets them make peace with.
- A raid that never marched across the map no longer brings a warlord or spends an avenger's oath, even if the raiders arrive on foot.
- A town that was conquered gets a warlord of its new owner once it sends a real war band.
- Long messages at the top of the screen no longer run off the edge: they come as several short lines.
- A prisoner you give back to their own people counts as set free: their people no longer hold a grudge for "selling them to slavers".
- Silver that arrives by drop pod keeps away from forbidden silver on the ground.
- A missing faction or a town with broken data no longer stops daily life in the rest of the world.
- A people can no longer lose its leader for good when a visitor takes the leader's place; a people without a leader in your save gets a new one when you load.
- Settler groups can found towns again.
- A small raid keeps the weapons its people bring. In larger raids fewer raiders carry weapons of a later age.
- Nobody demands tribute in a colony's first thirty days, or when your difficulty has major threats turned off.
- Visitors whose people are at war say so, and no longer speak of "war at home" when their own town is at peace.
- Leaving the landing site screen stops the old world's history, even if you immediately start another world.
- When two avengers live in the same town, the one who swore to return leads their own raid.
- Faction cards show the day visitors actually arrived at your colony, including warlords.
- If you land after history fails, merchants no longer take orders that can never expire. Loading an affected save returns the goods to town.
- An open faction card no longer rereads the whole chronicle every frame while the game is paused.
- Caravans no longer bring news home after you prepare a save for removal.
- Caravan news and faction cards no longer keep your previous world in memory when you start another game.
- If another mod changes the world camera, the history replay can still run without moving the view.

### Known issues
- Not yet tested: a gravship colony that moves, and the restart after the Archonexus ending.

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
