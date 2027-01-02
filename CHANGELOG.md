# Changelog

All notable changes to Living World are listed here. Format: [Keep a Changelog](https://keepachangelog.com/en/1.1.0/);
versions follow [SemVer](https://semver.org/) (minor = feature release, patch = fixes only).

## [0.22.1] - 2027-01-02

Small repairs. Your saves load as they are.

### Fixed
- A former colonist who helps defend their town no longer stands there unarmed when the town's weapons are bound to their owners. They
  get a weapon that is free, or a new one like a bound one.
- A known person who joined you from a hostile people, was banished and is arrested before they leave is a prisoner of that people
  again, so it can offer a ransom, and you can send them home.
- A people that promised silver for a road pays no more than it has when the road is done. The offer says so, and the letter at the end
  gives the promise and the payment.
- Goods you ask of a tributary are counted properly: "26 simple meals".
- A ruler's long goal is shown in full on the Factions page.
- Mercenaries For Me: a hired squad on the march comes in the way it set out, also when that mod's era changes meanwhile.
- Wares that have no room on the traders' pack animals at your gate are left behind. In 0.22.0 their town got stores and silver for
  them that it had never given.

### Guide
- In a war in which you chose a side, the other side's merchants stay away and its towns are shut to you. Its other visitors may still come
  while it isn't hostile. The guide says so now.

## [0.22.0] - 2027-01-02

**Why?** shows the reasons behind wars and raids. You can take a side when neighbours go to war, released prisoners walk
home, and the world remembers a colony that ended.

### Before you update
- **Keep a copy of your save.** Saves from 0.5.2 on load, and the history in them stays as it is. To go back to 0.21, load
  that copy with 0.21. A save from 0.22 is not safe in an older version.
- **Biotech: polluted land on the world map now cleans itself**, also in a running game. Turning it off later does not bring the
  pollution back. If you want to keep it, turn off **The land recovers** in the mod settings from the main menu, before you
  load the save. [More](docs/guide/settings.md#pollution)
- **A colonist already away as a mercenary or defender** gets the new chances below. Look at their weapon and armour before you send the next one.
- Nothing is made up for the past. Older wars and raids have no reasons, a war that already runs offers no side, prisoners who
  left earlier are not listed, and a colony that fell earlier gets no entry.
- To take the mod out, [prepare the save first](README.md#upgrading-or-removing-the-mod). That also removes the mod's own letters.

### The Why? button
- Click **Why?** on a war, a ruler's new goal or a raid, in the letter or in the Chronicle. It shows what was known at the
  time: the grudge and where it came from, the towns they both claim, who was stronger, a ruler's vow, the deed a raid answers.
- A raid that only your storyteller sent says so. Your own choice of a side has its reasons too.
- The newest 400 explanations are kept, each as long as its entry in the Chronicle.
- War letters still open from before 0.22 have the button too. It says that the reasons were not recorded.

### Choose a side in a war
- When two peoples at peace with you declare war and both have a town near one of your homes, the letter offers
  **Stand with …** for either of them. You see the price before you agree: about +20 goodwill with your side, and -40 to -50
  and a grudge with the other. Close the letter to stay out.
- Until the war ends, the other side's merchants stay away and its towns let you in neither to visit nor to trade. Gifts still pass. If your choice
  made them hostile, they may raid you for it.
- **Step back** on the war's card ends it early, for about -20 goodwill and a grudge with the side you leave.

### People who leave walk home
- Prisoners you release or ransom, slaves you free and colonists you banish walk to their home town on the world map, if
  their people still hold it. The town hears of them when they arrive. A released or ransomed prisoner who gets there usually
  earns you 3 more goodwill.
- A prisoner returned for silver or peace walks out of the cell. You are paid at once, whatever happens on the way.
- Who cannot walk, or has no way home, is home at once as before. At shut gates they wait, then try another town.
- **Chronicle → People** remembers prisoners who were ransomed, returned for peace or who escaped, normally the last 12. You see where they
  went, what you were paid and how you treated them. Some come back, with visitors or with a raid.

### Sending a fighter
- Weapon, skill, armour, health, hunger, rest and mood now decide how a mercenary contract or the defence of a former home town ends.
  The letter shows the chances and one way to improve them. **Weak or badly armed fighters die more often than before.**
- **Send somebody else...** lists all your fighters with their chances and how much each helps the town. The pay is the same.

Chances in percent to come home **unhurt / wounded / dead**:

| | Before, everyone | Unarmed, Melee 3 | Bolt-action rifle, flak vest, Shooting 8 | Charge rifle, marine armour, Shooting 12 |
|---|---:|---:|---:|---:|
| The town holds, and every contract | 70 / 25 / 5 | 44 / 38 / 18 | 70 / 25 / 5 | 85 / 14 / 1 |
| A former home town falls | 35 / 49 / 16 | 42 / 39 / 19 | 55 / 33 / 12 | 63 / 28 / 9 |

### The world after you
- When your last people are gone or you abandon your last home, the Legends, the Chronicle and the towns around you
  remember the colony: its name, the day, who held the map and up to eight names.
- A home you abandon leaves a ruin with its name. A caravan can explore it, but finds no goods there.

### The land recovers (Biotech)
- Polluted tiles slowly clean themselves, first where it is warm and wet. A wholly polluted tile looks clean after about 5 years in a
  rainforest, 10 in a temperate forest and 40 in tundra. A town whose land recovers gets its harvest back.
- Your own tile and towns where at least half the people are Wasters are left alone. If World Pollution Decay is active, that mod does it instead.

### Helping a town against animals
- Your caravan often comes in close to the fight now, sometimes at the side of the town, sometimes on its far side as before. Where the land leaves
  no room, it comes in on another side, or stays outside. The first message says where.
- Recognised training on town targets costs no goodwill. [What counts](docs/guide/wars.md#joining-the-defence)

### Trade
- A merchant prince's extra silver is really in the packs, so you can trade for it. Their people pay for it, and a poor people brings less.
- Hungry visitors pay one and a half times the value of the meals they take, rounded, and ask again if the price has changed.
- Traders you met on the road bring to your gate the ordinary goods they had left, as far as these fit on their pack animals.
  The rest goes back to their town.
- Offers and requests say first who wants what, then the price, the deadline and the penalty.
- An order stays open when you answer its letter after the merchant has left. Packing help leaves out what a town refuses.
- Towns trade only with towns their merchants can reach, and along a chain of finished roads also farther away.
- With market prices off, weapons worth too little to arm a town stay on sale when you sell medicine
  reserved for plague patients in the same deal.

### Easier to find
- Ten short hints stand where you look, such as who would march against an enemy and for how much, what the white
  bar on a town means, or which relative you could invite.
- New icons. Click a town in the Chronicle to see it on the map. Pages, stocks and war fronts stay up to date through the day.
- A selected town names its polluted land before the goods it is short of.

### Repairs
- A former colonist or a colonist's relative can no longer end up as a body in a ruin, or vanish when the game picks them for a fight
  that never starts or for sale by merchants on the road.
- A raid that is tired of war, lost its home or swore revenge keeps its courage when you load a save.
- Sales, gifts and ransoms count once, also when you save in between. So do a prisoner's death and a drug epidemic.
- A town closed to you in a war no longer invites you to its fair. An ally that sends nobody says so.
- A prisoner who once went home for ransom no longer brings the price of a famous warlord.
- Raids, visitors and people on their way home come even when the world map is full, up to five times the limit you set.
- Many smaller texts.

### Other mods
- **Vanilla Factions Expanded - Medieval 2:** pillagers set out from a town of their clan. You see them coming and can meet them on the road.
- **Mercenaries For Me (Continued):** a squad hired against you marches from a town of the faction that paid, with a warning. The warning says
  "maybe" when that mod could make it stronger on arrival. An heir who is your guest cannot be rented out.
- **Simple Warrants:** its hunters still come for the one they want, at once.
- **Trading Control:** traders and visitors you send away leave in order, and their silver goes home with them.
- **Hospital:** patients come neither from factions you refuse nor with plague when you refuse it, nor while their enemies are your guests.
- **Hospitality:** captives are no longer in the guest list.
- **Eternal Pawns:** it leaves people Living World still needs alone, when it brings veterans back and in its yearly pass.
- **Dynamic Trade Interface:** its trade window keeps the button for orders.
- **Remember Me?:** a colonist who returns and becomes a ruler keeps their name and seat. Nobody takes their place in a group of visitors.
- **World Tech Level:** tribute goods that a lower level no longer allows go back to the town instead of being lost.

### Known problems
- With Vanilla Factions Expanded - Settlers, handing in a living bounty prisoner can count as a loss or an escape.

Joining a town's defence goes back to an idea by Chris_::;[NOR] (Steam). Thank you!

## [0.21.0] - 2026-12-31

Saves from 0.5.2 on load as they are, and the history in them stays the same.
There was no release 0.20: The Reeve was meant for it and comes with this one.

### The Reeve, a storyteller of our own
- The dangers are Cassandra's. Traders and visitors come more often the better your colony is tied to the towns around it, and
  never less often than with Cassandra. Choose The Reeve for a new colony or in a running game.
- With any storyteller, a road between your colony and the nearest town of a faction makes its people a little likelier to come.
- The section 0.20.0 of the changelog tells all of it.

### The world makes sense to a reader
- Rulers no longer all go for the same weakest people. A ruler counts who is already after it and may pick another one.
  New worlds get a somewhat different past because of this.
- The news tells the cause right before what came of it.
- Wars without a battle end spread out. A people that let one fade waits ten days before the next.
- A town that raided you in the last fifteen days is less likely to send the next raid, if its people have another town in reach.
- Raids, caravans and visitors to your colony come even when the world map is full. Only the peoples' own groups wait.
- The living world says plague, as its history does. It said sickness before.

### Animals, insects and mechanoids attack towns
- Maddened animals, insects from under the hills and mechanoids attack other towns, as they attack your colony.
  With three or more towns near you, expect one or two such attacks a year among them at normal world pace, and fewer
  with one or two towns. Far away there are more the bigger the world is, up to a limit.
- There is a warning first, of one or two days. Then the town fights for one to three days. Most towns with a full
  garrison win. A town whose soldiers are away or fell in a war is in real danger.
- A town that loses gives up people, soldiers, food and some of its wealth, and shows the damage for a while.
  It is never destroyed and never changes hands.
- You get a letter at the first sign when it is the town of a friend near one of your homes, a town you follow,
  any town of a faction you follow or a free town under your colony. That is one such letter a day at most, and it counts among the
  day's four siege alerts. Any further threat that day is one line. You hear nothing about towns of your enemies.
- The letter says what the town can lose and what you can do: join the defence against animals, or bring food to sell there after
  a lost fight. It names your former colonists who live there.
- One more line tells how it ended: how many people the town lost, and which share of its soldiers and its food. After a victory it
  gives losses only when more than 15% of the soldiers fell. It also says when you get a better price for food there, and
  when the next tribute from a free town under your colony will be smaller.
- When you attack such a town yourself, its attackers leave at once, and a line says so.
- A claw mark on the world map and a row on the Region page show every attack near you, and at towns you follow or
  that are under your colony: who attacks, the time left, how full the garrison is before the fight, and how much of the defence is left
  during it. The town's own tab and its pane on the world map show the same at the top.
- War bands wait before the walls until the fight is over, or go home after five days.
- These attacks keep to your game. A kind that your difficulty or scenario rules out never comes, and with major
  threats off there are none.
- The first 15 days are free of them. They count once in each save: from the start of a new game, or from the first day
  you play an old save with this version.
- The setting "Animals, insects and mechanoids attack towns" turns it off. An attack under way then ends without a result. If your
  people are in the town at that moment, they play the fight to its end first.
- The slider "How often towns are attacked" right below it goes from 0.5× to 4×. 1× is the number above; at 4× there are about four
  times as many near you. Its tooltip says how many a year to expect. You can move it in a running game: it counts from the next day on.
- Idea: Chris_::;[NOR] (Steam)

### Go there and join the defence
- When maddened animals attack a friendly or neutral town, a caravan that stands there before the fight ends has the button "Join the
  defence". The fight goes on where it stands, on the town's own map, and your people come in on the far side of the animals. Against
  insects and mechanoids you cannot join in yet.
- The letter says how long a caravan from home takes and when the fight ends, and tells you when only one that is already on the road
  can make it. If the button is grey, its tooltip says why. Going in never makes the town hostile.
- If the town holds and your people did at least 20% of the damage to the animals, it thanks you: up to 12 goodwill, a better name
  in the town and a line in the chronicle. It also thanks you when all its soldiers fell and your people beat the rest: the letter then
  says so, the goodwill is the same. A faction pays goodwill for this at most twice in 120 days. Leaving early earns nothing and
  costs nothing: the town fights on alone. If a second caravan of yours is still there and strikes at the animals, the help goes on and counts.
- Animals that reach nobody for four hours give up, also when only your people are left standing or a caravan has come to fetch a downed colonist.
  Shots at animals that are leaving no longer count as help. A rescue alone earns no thanks.
- The town's tab and the Region page say the town is safe as soon as the animals are beaten or driven off, even when your people or the town's
  soldiers had to finish the fight alone.
- Stray shots and explosions that hit the town's people or walls close to one of the animals are forgiven, up to 30 goodwill in each
  fight. Everything else costs what the game says.
- What the fight cost the town on its map is what it has lost afterwards. The town's dead leave no weapons and no clothes, and there is
  nothing to loot. Even if all its soldiers fall, the town stays and keeps its owner.
- You can help one town at a time and go in once in each attack. A second caravan can follow your people while they are there, to fight or to bring home
  whoever cannot walk. A colonist who lies there keeps the town's map open until somebody fetches them.
- Animals and mechs you leave behind in the town are not lost, and neither is what they carry. They join a caravan of yours at the town, or walk home, or wait
  outside the town as a caravan. A message says which.
- A colonist who grew up in a town of friends may ask to go and defend it, against insects and mechanoids too. Former colonists who live there stand
  among its defenders on the map, and keep their own weapon and belongings when they fall.
- Before you prepare a save for removing the mod, bring your people out of such a town. The mod refuses to prepare it until then.
  Switched off without that, the game takes the town for one you have destroyed.

### Avengers
- An avenger who comes with a raid now shoots at the colonist they swore to kill whenever that colonist is in range and in sight. Until now they
  walked towards them, but mostly fired at whoever stood nearest. They hit no better than before, and still hold back when their own people are in the way.
- With Smarter Combat AI, an avenger goes for that colonist too. The rest of the raid fights as that mod decides.
- An avenger cannot see an invisible colonist either. They fight the others until that colonist can be seen again.

### Repairs
- A prisoner you let go counts as released the moment they leave the map. If another mod gave them a new people right there, their
  town took them for lost: no thanks, no line in the Chronicle.
- A warlord or an avenger whom another mod puts into a raid is announced like any other who comes back.
- A warlord who rides with a raid no longer takes the place of a raider who has family or a history with somebody. That person could be gone for good.
- A former colonist can no longer vanish when you open trade with merchants on the road. The game could pick them as a slave for the merchants, who
  carry none, and they were gone for good, with their family ties.
- The letter about a trader names their town again when another mod adds something to such letters.
- A pickup agreed with a merchant who has only just arrived and still stands on the map's edge holds. They left at once with their whole
  group, and the pickup was called off.
- A merchant whose pickup is called off in the moment you agree on it no longer keeps the job.
- Nobody under 18 becomes a warlord, counts as a hostage or is asked for with a ransom offer. A raid's best grown fighter becomes the warlord. A
  minor you capture still has a home town, and it still hears when you let them go. Warlords and hostages in old saves stay who they are.
- The offers for a band for hire and for military aid tell its strength in words, like every other text about a band.
- A camp whose time is up says that it storms at any moment, not "in 0 seconds".
- Smaller texts: the warning about a camp on the way reads better, long lists of neighbours and long names of goods are no longer cut off,
  and the line that folds the movement legend looks like a button.

### Other mods
- They Remember: use both. It remembers persons, Living World remembers towns. When you let a prisoner go, their town hears who saw them off
  and whether they left as a friend, and visitors from there retell it. A prisoner who goes home by ransom or by peace is known to They Remember,
  as somebody let go by the colonist they liked best.

## [0.20.0]

Not released on its own: it came with 0.21.0.

### A storyteller of our own: The Reeve
- Choose The Reeve on the storyteller page, for a new colony or in a running game. The dangers are Cassandra's.
- Traders and visitors come more often the better your colony is tied to its neighbours: friendly towns in reach,
  their goodwill and your name there, roads, trade pacts and their own trade. With nobody in reach they come as often
  as with Cassandra. With ties, expect about as many as with Cassandra and your neighbours' own visits together, or more,
  up to about twelve caravans and eight groups of visitors a year. A war between two neighbours who both
  have a town in reach is felt: up to half of the caravans their towns would add stay away. It never brings the number below
  Cassandra's own. The Region page names a war that costs you at least half a caravan a year, and about how many it costs.
- What your ties add beyond Cassandra's own dates comes from the town with the best ties to you: a road, a trade pact or
  a good name there. The letter says so and names the reason, such as "Stonebridge sent them because of the road between
  you." While no town has one of the three, the sender is drawn as with every storyteller. After you load a game, the line
  is missing for groups that were already on their way. With Hospitality only the caravans have it.
- A relative you invited comes with The Reeve too, in place of one of the groups of visitors.
- New people come more readily until you have about 20. That fades out at about 30.
- Chronicle → Region says how well tied the colony is now and what would help. While you have no friend yet, it names
  one first step, such as a gift to a certain town, and how many more visits that brings. Other storytellers do not show this.
- A save never depends on The Reeve. Without Living World it opens with Cassandra. With the mod back, The Reeve is
  still chosen, unless you prepared the save for removal or saved it without the mod. Still prepare a save before you remove
  Living World, or you lose people, bodies and silver travelling with its groups.
- With other storytellers only the sender of a group is chosen a little differently, as below.

### A road brings your neighbours
- With any storyteller, a road between your colony and the nearest town of a faction now improves the odds that its people
  come, as much as a trade pact does. An example: five factions, and one of them has a town halfway in reach. Of 100
  groups that faction sends about 25. With a road or a pact it is 27, with both 29. All alike it would be 20.
- The bounds are the old ones: each faction keeps between half and one and a half times its even chance. Without a road
  nothing changes.
- Under The Reeve each road to a town in reach also counts for more: one alone leads two fifths of the way to the best trade.

## [0.19.1] - 2026-12-30

A small repair of texts. Thanks to DK 47423 on Steam, who asked why a war band of "100 something" came as three people.

- The strength of a band was a number of raid points, which read like a number of people. Letters, messages and the world map now say it
  in words, from "one or two people" to "an army". The raids themselves are as strong as before.
- Offers of hired bands, military aid and garrisons keep their numbers, because you compare them. The glossary and the
  offer of a hired band say that such a number is fighting power, not people.
- The Chronicle's line about a trade caravan on its way starts with the kind of trader and is shorter, so long names no longer cut it off.
- When a prisoner's home town has fallen and no other town of their people can pay, the ransom letter says that nobody can pay now.
  It no longer names the fallen town, and you can accept only once a town can pay again.

## [0.19.0] - 2026-12-29

### Neighbours come first
- With any storyteller, visitors and trade caravans are usually more likely to come from a faction with a friendly
  town in reach. A trade pact and a good name in that town improve the odds. Two near neighbours compete with each other.
- This needs **Parties on the world map**. With Hospitality, its guests are still chosen by that mod.
- Distant factions still come. Each faction keeps between half and one and a half times its old chance.
  When no neighbour qualifies, the choice stays the same.
- The storyteller keeps its usual schedule. Requested traders, invitations and deals with a particular town
  keep their agreed origins.

### Repairs
- A kidnapped colonist whom another mod brings home is free. The ransom letter closes and nobody can be paid for them again,
  and they no longer change sides while they stand in your colony. Saves in which this already happened are put right on loading.
- Preparing a save for playing on without the mod waits for every kidnapped colonist who is on the way home, and names them.
  Without the mod the game would still count them as kidnapped.
  After 3 days it goes on without them. Whoever is seen on the way by then no longer counts as kidnapped; the others are named.
- An error in one part of the world simulation no longer stops the parts after it or the days to come. The log names the
  part once, and it is tried again at its next turn. **Write a report** counts how often each part failed
  since you started or loaded the game.
- A world saved with 0.5.2 or earlier keeps **Frontier expeditions** on if you had switched it on, also when none had set out yet.
  The default of a fresh installation does not switch it on there.
- Traders you hired to take a body home no longer give up when it got lighter after you booked them.
- A town's inspect pane calls the × number local scarcity, as its **Town** tab does, and so does the glossary. The number is not the price.
- The inspect pane of a town your caravan has just left fits without scrolling, and long buttons are no longer cut when the
  world map has no room for another party.
- When a hostage's home town is gone or has changed hands, the ransom offer comes from the nearest town their people have left.
- A ruler who gives up a goal no longer takes up the same one at once.
- The replay after a world's history gives you time to read: each text stays at least 4 seconds, longer texts longer.
  You can pause it, go back and forward and jump to the end, also with the arrow keys and the space bar.
  Full shows each recorded event on its own as long as the replay fits into five minutes, about 60 events.
  With more, a step covers several and names the weightiest.
- The world news speaks of radio chatter only while your colony has a comms console with power.
- Merchants on their way to you or waiting outside say what kind of trader they are: in the message or News entry when they
  set out, in the letter when they have to wait, and in their inspect pane. The letter also says what such a trader usually brings.
- When a raid comes on foot without marching from a town, its letter says that nobody saw it coming, and why if the reason is known.
  The log names the reason for every raid that did not march, also for raids other mods stage themselves.
- The News entry of a new prisoner speaks of a ransom only when their people have a town to ask from and the silver to pay.
- A peace that costs tribute says who paid it.
- What a raid cost the town that sent it is always said in the same words.
- The Chronicle no longer writes "1 warriors" for a raid by a single raider.
- The terms of an order a town offers you say "Due" once.
- The letter of merchants or visitors who wait outside names their people. When the group in their way can be asked to leave, it says how:
  a trade caravan through its trader, guests of Hospitality on their Guest tab.
- The buttons of the history replay fit their labels in every language.
- One town or people with broken data, say from another mod, no longer ends the generated history. It is left out for that day;
  the log and **Write a report** name it with its mod.
- The ransom letter keeps its town: who asked also pays and takes the prisoner in, even if a nearer town could ask by now.
  If that town shuts its gates against sickness before you answer, the next open one takes over and the letter names it.
- Periods such as "3 days" are coloured once in our texts, no longer twice over.

## [0.18.0]

With Ideology, people you convert and send home win some of their town over to your ideoligion.
Saves from 0.17 load as they are.

### Your ideoligion spreads
- It starts with someone you converted who goes home: a prisoner you release or ransom, a visitor, a guest heir or a patient.
  A colonist who goes to live in a town brings it too. Someone who breaks out does not.
- Each of them wins over about 8 people in 15 days. A known person counts double, an heir three times and a ruler four times.
  A village turns sooner than a city, by 1% of its people a day at most. The same person never counts twice.
- The town's tab shows the share of your ideoligion, who brought it and who still preaches it. You get a message when a tenth
  of the town follows it and when it becomes the largest faith there.
- If your colony changes its ideoligion, people who went home with the old one go on preaching that one.
- Rulers of another faith may forbid yours for a year once 15% to 30% of the town follows it. That silences whoever preaches
  there and costs 4 goodwill. Nobody is sent back to you. Rulers who share your faith are glad of each person who brings it (2 goodwill).
  One faction's answers move goodwill by at most 12 in a year.
- Taking a town ends any ban on your faith. Its rulers cannot forbid it while you hold the town.
- Only towns change. A faction does not take up your ideoligion because of it, and a town won over does not change relations
  by itself. Only the rulers' answers do.
- **Your ideoligion spreads** is on by default and needs **Faiths spread between towns**.

## [0.17.0]

With Anomaly, meals from your kitchen can bring an outbreak to another town.
A save from 0.16 starts with no infected meals counted against you.

### Far settling
- New worlds send scouts and settler columns to found towns 30 to 80 tiles from home. You see them on the map,
  and the Chronicle tells of distant towns and lost columns.
- After an update **Frontier expeditions** is off in a running save, unless you had it on. Turn it on in the mod settings
  inside your loaded game. In a game the setting changes that world only.
- At the main menu it sets the default for new worlds. Settings from an older version may leave it off.

### Anomaly in towns
- Meals you sell or give in the trade window can carry an infection. The trade window gives no warning.
  Towns use up the meals you hand over, clean or infected. You cannot buy them back.
- The parasite must come out before you can warn the town from a comms console or a caravan there.
  Only half the carriers count, rounded up. You lose at most 10 goodwill. The town can still fall.
- After 30 days, a town that received enough infected meals can fall silent even if you had no idea.
  Capitals, last towns, towns with a map and towns protected by a quest survive, and so do all towns with
  "Conquest and razing" off.
  A town that fights off the outbreak shuts its gates for ten days. Without a warning, the town and
  its merchants take no food from you for 60 days. You can still buy food unless you knew about
  the infection when you traded.
- A red sign with a white bar marks shut gates on the world map. Select the town to see what happened.
- Travellers can bring the infection back. If the town falls silent after eating your meals,
  a group of three or more survivors can also include a carrier.
- With major threats on, the dead can walk in the ruins of a town lost to plague or infected meals, for the
  first five years. They may reach your colony once, three to eight days after the fall. The range is
  8 tiles, or 15 if your meals caused the fall.
- **Anomaly in towns** starts on with Anomaly and needs **Sickness in towns**. Turning it off clears
  the risk in towns and cancels pending swarms. Ordinary plague continues.
- Idea: schraider (Steam), who asked for tainted food that brings shamblers or metalhorrors. Thank you!

## [0.16.0]

Living World 0.16 lets a sick town shut its gates, recover with your help or fall silent.
Saves from 0.15 load as they are.

### Sickness in towns
- Plague usually lasts 18 days. A town short of food or medicine loses more people. Its tab shows how many are still at risk.
- After three days the gates shut. You can still sell or give food and medicine. Visitors remember the lives you saved.
- Travellers can bring plague to the next town or to your door. You can turn them away. By default, only colonists who meet a sick traveller can catch plague from the group.
- If deaths would pass half the starting population, the outbreak ends early. With "Conquest and razing" on,
  the survivors leave and people you know may come to you. You can explore the ruins once.
  Capitals, last towns, towns with a map and towns protected by a quest always survive.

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
- When your scenario disables plague, Living World lets travellers in without giving them plague.
- Once a faction offers its highest ransom for a hostage, it waits 30 days before asking again.
- Bandits ask no toll for the first 15 days of a game.
- A caravan needs passes for at least half your people to get through a bandit camp after a merge.
- Cancelling a gift by drop pod or caravan no longer frees a prisoner you meant to send home.
- Changing languages no longer makes a war you called, an ally's war or a war to win back a town end after thirty quiet days.
- Towns with shut gates no longer take deliveries of ordered goods other than food and medicine, and no band can be hired against them.
- Mourners wait for a sick town to open its gates before they set out or go home.
- An order accepts the same goods at a town gate as at your colony.
  They must be allowed, fresh, of normal quality or better and at 90% health or more. The cheapest go first.
- Buying one grade of a good and selling another in one deal now changes the town's stock by the difference.
- A town only counts goods that really changed hands in a deal.
- When a town asks for help, what you buy there counts against what you deliver. Towns no longer ask for livestock.
- Selling the same animal to a town more than once during a fair improves relations only once.
- Towns use the goods you sell even when you sell a loaded pack animal or a visiting trader takes the goods in person.
- Merchants you asked for head straight home after the visit.
- With a gravship landed, envoys, hired bands and wards use your settlement as their home.
- A caravan needs an adult colonist of sound mind to attack a camp.
- Trade suggestions leave out drugs a town has banned and keep the legal ones.
- Open matters shows how much of an ordered good you have right now.
- Generating a world's history no longer hides pawns from other mods that reuse the same list.
- Long world histories use less memory for the map replay while showing the same towns and borders.
- An error in another mod during world creation no longer triggers false warnings that Living World had to repair itself.
- If you promise a ruler to destroy a town and the time runs out, you lose the goodwill the promise gave you.
- The letter of a raid now says when it comes because you did not pay a tribute.
- A tribute demand that is withdrawn now says so.
- If plague shuts a town's gates while your colonist is there, the notice says so. The Region page counts the wait.
- If the merchant who ordered goods from you dies, is captured or joins you, a message says the order is off.
- Nobody comes for ordered goods, and no neighbours visit, from a town whose gates are shut by plague.
- The letter about a hostage and the list of open matters name the earliest day a rescue can come. They were at least five days too early.
- In the first 15 days, a bandit camp says that it does not take tolls yet, and for how many days.

### Other mods
- With Hospital, nearby towns can send plague patients even after the gates shut. Your doctors can catch plague. Patients who go home cured reduce the toll, and visitors may thank you.
- Hospital patients and peaceful visitors leave one another alone, even after dismissal. Visitors no longer wait outside because of a patient.
- With Contagion, you still decide whether to let travellers from a sick town in. Contagion handles the spread of plague. Living World skips its checks at 12 and 24 hours.
- With Contact Tracing, travellers and hospital patients can bring plague to your colony. Contact Tracing handles the spread, and colonists can pass it on.
- Hospital now leaves people travelling or expected elsewhere out of mass casualty events. It also avoids sending patients into a group of their enemies.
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
  name the people of your colony held there. Guest heirs and quest lodgers are exempt.
- After at least three days the town asks a ransom of 1.2 times the colonist's market value, rounded to the nearest
  50 silver and at least 50. The price stays the same.
- Pay from the letter or from "Open matters" on the Region page. The colonist comes home to the first colony
  that can pay in full.
- You have 42 days from the letter to pay. The town asks once more with 15 days left. If nobody pays,
  the colonist stays in the town as one of its people. Both letters show the time left when opened.
- While the gates are shut, the town waits to ask for or take payment and the countdown pauses.
  Even if you make peace, the captive waits for the gates to open.
- While you have no home on the planet, the town waits to name a price, the time to pay stands still and
  anyone set free waits for a home to come to.
- If the town falls to an enemy of yours or burns down, the captors take the colonist to their nearest
  open town. If all the gates are shut, the move waits. The price and time left to pay go with them.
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
Thanks to schraider on Steam, who asked for ways to wear a town down with waste or drugs, or to start a revolt.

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
- Selling or giving hard drugs such as flake, yayo, go-juice or wake-up in the trade window can hook people
  in the trader's home town. Their faction must still own the town, track goodwill and be at peace with you.
- The price tooltip shows how many people will be hooked after treatment and when trouble or an epidemic starts.
- A town in trouble works less and grows restless. During an epidemic fewer people stand guard, the town
  stops trading hard drugs with you and you may lose goodwill. A letter tells you when the ban begins.
- Medicine can help even an enemy town. Plague patients come first. Every 40 silver of medicine left,
  at market value, cures one addict. The tooltip estimates how many the medicine in a deal cures.
- Some of the people who come to you from a hooked town are addicts too; your own colonists from there learn
  of it, get a thought of their own, and visitors from there speak of it.
- "Drugs sold to a town can hook it" starts on and needs "Settlement economies". Switch it off and sales hook nobody.

### Backing a rising
- In the diplomacy window of a people that lost a town to an occupier, an option reads "Back the rising of <town> (<silver>
  silver)", priced at 1000 silver plus 3 per person of the town.
- It estimates when unrest will reach 60 percent and shows the goodwill at stake. Closed gates can delay the rising.
- Your envoy carries the silver to the town's founders. If the town rises, it returns to them, the occupiers bear a
  grudge and the chronicle says the colony paid for the rising.
- If the occupier would lose its last town by it, the option says so.
- If the founders cannot take the town back when your envoy arrives, the silver comes home.
  Once they accept, the town has 60 days to rise. After that the silver is gone.

### Polluted land
- With Biotech, "Peoples of the towns" and "Settlement economies", pollution can cut food production
  and make plague likelier. It must rise by more than five percentage points above the town's starting level.
- The town's tab shows the loss of food. A town where Wasters make up at least half the population is spared.

### The guest heir
- A friendly ruling house asks by letter whether its heir may live with the colony for a season: "Welcome
  <heir>" or "Not now"; no answer means no, and nothing is lost.
- The heir joins the colony as one of your own, and riders from the house's town come when the season
  is over. They may leave a little silver in thanks.
- You may send the heir home early at no cost, but the riders leave no gift.
- Selling them, deliberate killing, fatal organ harvesting or starvation in captivity can cost 50 goodwill and start a grudge.
  The house mourns other deaths without blaming you.
- An heir who walks off your map goes home to the house.
- When the house loses its ruler, the heir is called home and rules in the ruler's place; a house that has lost
  its town keeps the heir with the colony for good.

### Trade
- With dynamic prices on, towns and their merchants put the market goods you sell them to use.
  You cannot buy those goods back in the next deal. What the trader had before stays on offer.

## [0.10.0]

Living World 0.10 keeps long histories in balance and lets ruling houses name heirs. Saves from 0.9 load as they are.

### Rulers, seats and heirs
- With "Notable people" on, a ruler who bears the house name and holds its seat can name a suitable heir.
  The seat's page names the heir when there is one.
- When the ruler dies, their heir can succeed them. A house that splits away keeps its own heir.
- Under "Rulers and heirs" the People page shows rulers even when they have no heir. Heirs you have never
  met appear there too, apart from the people you know.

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

Living World 0.8 gives new worlds a past. Saves from 0.5 keep the history they have.

### A world with a history
- The default history for a new world is now thirty years instead of two. You may find ruins, named wars,
  fallen peoples and a second generation of rulers when you land.
- While the past is generated the borders change on the world map, and afterwards the recorded events replay on the map until you skip the replay.
- The same world seed with the same settings now gives the same history.

### Wars and their endings
- A war can earn a name when a town is taken or razed, such as "The War for Silverbrook (5503)".
  A war lasting at least three years can earn a name for its length once it ends.
  Ancient feuds and wars that end without a battle get no name.
- The news of a war's end says which towns fell and how long the war lasted, or whose envoy brought the peace.
- After landing, with "Faction diplomacy" on, an ordinary war can end after 30 days without a single battle.
  Both sides must be able to make peace. At most one war ends this way each day.
  See [how wars end](docs/guide/wars.md#how-wars-end) for the exceptions.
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
  Thanks to CordialVillain on Steam, who asked for a way to stop or reset the technology.
- Rulers with goals and ruling houses that last for generations.
- Raids, caravans and visitors that travel from real towns and bring news.
- Notable people who come back: merchants, warlords, freed captives, colonists' families.
- Blood feuds, mercenary contracts, ransoms, commissions and your own envoys.
- A Chronicle tab with the world's history and your colony's legend.
- Compatibility with Hospitality and Spaceports; every subsystem can be switched off, and a save can be prepared for
  removing the mod.
