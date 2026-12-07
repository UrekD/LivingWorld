# Living World

**[Subscribe on the Steam Workshop](https://steamcommunity.com/sharedfiles/filedetails/?id=3846875441)**

> **Proof of concept, work in progress. AI-generated under human direction.** Tested in an automated harness and one
> short play session. Use a copy of your save. [How it was made and tested](docs/HOW-IT-WAS-MADE.md).
> Questions: [FAQ](docs/FAQ.md).
>
> Community-made mod. Not affiliated with or endorsed by Ludeon Studios. RimWorld is © Ludeon Studios.

RimWorld 1.7 mod (work in progress). The world beyond your colony is a living simulation in the spirit of Dwarf
Fortress. Factions, settlements and people keep living, trading, fighting and changing on their own. What the
storyteller sends you comes from that world, and what you do feeds back into it. Requires
[Harmony](https://github.com/pardeike/HarmonyRimWorld).

## Screenshots

These captures use test worlds. Some earlier tour shots show the Development toolbar. The six latest shots
were captured with Development mode off.

| | |
|---|---|
| ![Chronicle: News](docs/screenshots/chronicle-news.png) | ![Chronicle: Region](docs/screenshots/chronicle-region.png) |
| World news ranked by significance | Open matters and local news |
| ![Chronicle: Factions](docs/screenshots/chronicle-factions.png) | ![Chronicle: Markets](docs/screenshots/chronicle-markets.png) |
| Faction profiles | Town prices by commodity |
| ![Borders on the world map](docs/screenshots/world-borders.png) | ![War fronts overlay](docs/screenshots/world-war-fronts.png) |
| Territory and trade roads | Recent battles and marching bands |
| ![A war band on the world map](docs/screenshots/world-warband.png) | ![Settlement tab](docs/screenshots/world-settlement-tab-arms.png) |
| A marching war band | Arms supplied by your colony |
| ![Diplomacy dialog](docs/screenshots/diplomacy-dialog.png) | ![A town held as a tributary](docs/screenshots/world-tributary.png) |
| Envoy missions | A free town paying tribute |
| ![Road contract offer](docs/screenshots/world-road-contract.png) | ![Friends inside the walls](docs/screenshots/world-friends-inside.png) |
| A paid road project | A former captive helps your assault |
| ![Attack the besiegers](docs/screenshots/world-siege.png) | ![A town's peoples and its siege](docs/screenshots/world-town-peoples-siege.png) |
| A caravan can attack the besiegers | A siege deadline, local faith and xenotypes |
| ![Attack the bandit camp](docs/screenshots/world-bandit-camp.png) | |
| A caravan can attack a bandit camp | |
| ![Option to request military aid](docs/screenshots/aid-call.png) | ![Request a trader from a town](docs/screenshots/request-trader.png) |
| Option to request military aid | Choosing a trader's home town |
| ![Ordering goods from a merchant](docs/screenshots/purchase-order.png) | ![A hostage offer](docs/screenshots/hostage-letter.png) |
| Reserving a merchant's goods | Ransom or peace for a warlord |
| ![Handing over a commission](docs/screenshots/commission-handover.png) | ![Merchants held outside](docs/screenshots/arrival-hold.png) |
| Delivering to the merchant's town | An arrival held outside the colony |
| ![Offer letter with Sell them now](docs/screenshots/commission-sell-now-letter.png) | ![Sell the order on the merchant](docs/screenshots/commission-sell-now-merchant.png) |
| Selling an order's goods on the spot | The merchant's Sell the order command |
| ![Sending a colonist abroad](docs/screenshots/abroad-menu.png) | ![Called home](docs/screenshots/call-home.png) |
| A teaching trip | A colonist's home calls for help |
| ![A price on a warlord](docs/screenshots/bounty-letter.png) | ![Asking a held town for goods](docs/screenshots/tribute-goods.png) |
| A bounty on a named warlord | Estimated medicine in the tribute preview |
| ![Bringing a fallen warlord home](docs/screenshots/war-dead.png) | ![A parent's invitation on the People page](docs/screenshots/invite.png) |
| Returning a warlord's body | Tracking a parent's invitation |
| ![Peace offer and faction news on the Regional desk](docs/screenshots/comms-peace-offer.png) | ![Introducing a colonist to a visitor](docs/screenshots/introduce-visitor.png) |
| Staged example with a hostile faction | Staged example with a visiting merchant |
| ![Call on radio colonist picker on a Chronicle Factions card](docs/screenshots/comms-call-on-radio.png) | ![Dated goodwill adjustments in Recent dealings on the Regional desk](docs/screenshots/comms-recent-dealings.png) |
| Choosing a colonist to call (staged example) | Dated goodwill adjustments (staged example) |
| ![Town memory and market advice](docs/screenshots/town-memory.png) | ![Records at a rebuilt town](docs/screenshots/place-resettled.png) |
| Staged exchange followed by sack damage | Staged same-day destruction and resettlement |
| ![Landing anniversary recap in Region](docs/screenshots/landing-anniversary.png) | ![Order from town in a merchant's trade window](docs/screenshots/order-from-town.png) |
| First-year recap from a 61-day run | Staged trader visit with seeded stock and dispatch |
| ![A faction's towns on the Regional desk](docs/screenshots/comms-towns-list.png) | ![Faction tech settings](docs/screenshots/settings-faction-tech.png) |
| Towns nearest your home, with follow pins (staged example) | Freeze faction tech or reset it to their kind's level |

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
  arrive from beyond the known lands and settle empty land. Two settings control it: *Factions learn new ages*
  (off freezes every faction at the age it has now) and the *Reset faction tech levels* button (every faction back to
  its kind's age; towns that grew on the higher age come down to what they can carry at once).
- **Rulers matter:** each ruler has a temperament of their own (ambitious, cautious, cruel, just, builder, …) and a
  goal: conquer a weaker enemy, avenge a grudge (perhaps against you), make their people rich, found new towns.
  Goals steer wars, peace and expansion. The Chronicle's *Factions* page shows the current aim and the faction's
  last recorded goal outcome. A disputed succession can split a large faction.
- Diplomacy runs on vanilla goodwill, so pawns on maps agree with the world. Neighbours drift apart, trade partners
  grow closer, wars are declared for reasons, allies join in, envoys carry peace offers and alliances.
- **Wars:** war bands march on enemy settlements and plunder, conquer or (rarely) raze them. Factions can be wiped
  out. Occupied towns resent their masters and may rise up. Big factions can split, and rebels found a new faction.
- **Fight in their wars:** you hear when a war band marches on a friendly or followed town near you. Before it storms a
  village or bigger it camps outside the walls for a day or more while the town's food runs down. A caravan next to
  the camp can *Attack the besiegers*: break the band and the town's people remember it (goodwill, fame, a deed, the
  war swings their way); fall back and the siege goes on with whoever is left.
- **Bandit camps** (setting *Bandit camps*): a pirate town with men to spare sends a band to camp for six to ten days
  where travellers pass, near your colony or beside a road. You read what was seen and when ("seen camping north-east
  of Town since 5th of Aprimay; strength about 80"), never an exact place or count. A merchant party or a party of
  travellers between two towns that walks onto a camp may be robbed or turned back, a neighbouring town may send a band
  to clear it, and a caravan of yours can *Attack the bandit camp*: break it and what the camp held lies on the ground,
  with a deed and a chronicle line. A robbery near your colony is mentioned once ("Bandits robbed travellers from Town
  near Colony"). No trader or visitor bound for your colony is touched in this version.
- **Expansion:** settlers found new towns and rebuild ruins, on free land or their own faction's, never close to
  your colony.
- **History before you land:** a new world first lives through some years (setting, 0 to 100, default 2; about a
  minute per 100 years, more on a large world). It starts with wars, ruins, new towns and a chronicle reaching back. The longer it runs,
  the more it changes the world: rulers grow old and die and their heirs follow (in the history and in play, a ruler
  has a yearly chance of dying that starts at 45 and rises with age; one who knows your colonists or holds a quest is
  spared in the history); peoples fall (a faction can lose its last town when another of its kind remains, and
  a faction you made a client of still can), and a people whose town rises against its conquerors may return; a
  faction that loses much of its land in a few years, or its capital in a famine, collapses and learns slowly for a
  generation, and years of poverty wear its learning away; the world has ages (dark and golden ones) written in the
  legends; a faction that grows past its means unrests and draws a coalition. Milestones (falls, ruins, risings,
  collapses, eras, dynasties, long wars) are kept as legend records that the chronicle's pruning never takes; the
  *Export legends* file lists them by year.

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
- **Records on the map:** ruins with a retained destruction record show it in *Records*. Rebuilt towns can show
  both events if records survive. With the road ledger on, *Records* can show builders and upkeep on visible
  two-way surface roads.
- **Town maps follow the world:** when you attack a town, a city has bigger grounds than a hamlet, and the defenders
  follow its garrison. Loot follows its wealth, and stockpiles are thin when its stores are low. A recent sack leaves
  damage, rubble and ash, and starving defenders are underfed. The inspect pane says how strongly it would defend.
- **Friends inside the walls:** a captive you once set free who lives in a town you assault gets word out: the town
  defends with fewer people (12% per friend, at most 25%), a letter names them, and the inspect pane lists them.
  Colonists with family or roots in a town your colony attacks take it badly.

**You can see it happen**
- Parties travel on the world map: merchants carrying goods between towns, war bands, envoys, settlers, travellers.
  Select one to see where it goes, what it carries and when it arrives.
- **World traffic:** the setting *World traffic* (Quiet, Normal, **Busy**, Bustling; the default is **Busy**, also for a
  config that has no value for it yet) sets how often towns send merchants and travellers out: busier levels send them more
  often, Quiet less often, Normal as often as before the setting existed. How many are on the map at once also depends on
  trade deals and on the cap. Busy and Bustling also let merchants trade with towns up to 6 tiles
  farther away along a finished road. War bands, envoys, settlers and tribute are not changed. Towns also send small groups
  of travellers and pilgrims to friendly towns nearby (*Towns send travellers to each other*; select one to see
  "Visiting …"): on arrival they nudge goodwill a little (at most four visits between two factions a quarter count, 0.4
  each, never above 40), carry a little faith with Ideology, and walk home; the Chronicle notes a few of them. *Parties on
  the map at most* goes up to 300 on the slider and, in a game, shows how many there are; an exact value can be typed in
  up to 5000 (experimental above 300: untested, may cost performance). Busy roads stop short of the cap so war bands,
  settlers and envoys still have room. *Normal* with the travellers off is close to the roads before the setting, not identical: merchants deliver at once from 24 live parties instead of 34 (at the default cap of 40, the peaceful ceiling that keeps room for war bands, settlers and envoys), and a path search has a time budget. Trade between two factions also feeds their politics and the spread of know-how, so a delivery's credit is divided by the level, which keeps both as at Normal.
- The **Chronicle** tab (book button) has the following pages:
  - *News:* the world's history, with dates, filters and jump-to.
  - *Region:* open matters by due time, with grouped actions kept together, then the landing anniversary recap
    and followed or nearby news. The recap can be empty if no entries survive for the last completed year.
  - *Factions:* traits, leader, strength, treasury, enemies and the latest notable news.
  - *Wars:* causes, battles and who's winning. A previous war can show its ending or just its end date.
    Without a prior record, that line is omitted.
  - *Settlements:* sortable table.
  - *Markets:* what nearby towns pay for each good, and *Routes*: where a good sells well, and buy-here, sell-there
    runs from your colony with estimated profit and travel days.
  - *People:* notable figures, including the dates you first and last saw a merchant or traveller where recorded,
    their age when known, and the colonists who know them.
- **World map overlays:** a button among the world view's bottom-right icons picks one overlay:
  - *Borders:* faction territory.
  - *War fronts:* the borders between factions at war, the last 30 days' battles, and lines from war bands to their
    targets.
  - *Trade:* the busiest routes and merchants on the road.
  - *Prosperity:* each town's land, from destitute to thriving, with famine marked.
  - *Shortage:* overall, or of one good.

  A legend at the top explains the colours. The same choice is in the mod settings.
- World news comes as a periodic digest. It groups plunders of the same town, names the attackers and can mark
  a fresh raid when a recent digest covered that town. Fresh raid rows can link to the dated report for a named
  town while the Chronicle keeps it.

**The storyteller's events come from the world**
- When the storyteller sends a raid, a war band sets out from a real hostile settlement. You get a warning with its
  origin and ETA, and can watch it march. Meet it with a caravan and you fight it on the road; beat it there and it
  never reaches your colony.
- World-dispatched traders and visitors walk from their towns and back, as surviving raiders do. Losses weaken
  their town. Verified native trader arrival letters name the town. Live merchant dispatches announce the ETA for
  trips estimated at six hours or more.
- **Military aid comes from a real town.** An ally answers the comms console (and the storyteller's unrequested
  reinforcements) from one of its towns within reach, with at most three quarters of that town's garrison and never its
  last defenders, never more than before. The town is weaker until its fighters come home, and its dead stay dead. A
  **nerf** to aid from held towns and small allies, a **buff** to tribal allies, who now come on foot when they are
  close. A held town's levy raises its unrest. *Request trader* lets you pick the town; its caravan walks from there.
- **Recurring people:** the merchant who traded with you comes back with the next caravan from that town, and the
  warlord who raided you leads the next war band in person. Kill a warlord and their town is weakened and swears
  revenge.
- **Markets:** trade prices follow the trader's home market. A starving town pays far more for food, and a town at
  war pays more for weapons. The tooltip explains why. An eligible town's *Living world* tab can suggest what to
  bring or buy when prices stand out. A *Market receipt* after a qualifying trade shows up to two stock changes,
  any aid progress and a button to show the market.
- **Town memory:** the *Living world* tab remembers the last verified caravan exchange at the town. It can show
  changes in ownership or sack damage since the exchange and the latest surviving record of a later local change.
- **Arms to the front:** weapons (and, at half weight, medicine) you sell to a town at war make its defence up to 20%
  stronger for a while; the settlement tab shows the supply. The buyer's enemies hold it against you (a grudge, a
  little goodwill), and the price tooltip warns you before you sell.
- **Aid requests:** towns short on goods name what they need, its value and the local deadline. Qualifying sales
  and gifts that earn goodwill count. Meet the target to earn fame. *Region* groups rows only where aid and
  commissions share a town and commodity. Unchanged renewals can stay quiet.
- **Fame:** treat a town's visitors well and your name is good there, which means better prices. Friendly towns
  nearby where you are well known send merchants and visitors of their own accord.
- **Colonists have roots:** a recruit remembers their home town and is shaken when it is razed, conquered or
  plundered, and glad when you help it. Colonists talk about the wars, prices, famines and their home towns.
- Merchants on the road stop to trade with your caravans.
- **Quarrelling neighbours:** merchants or visitors who reach your colony while a group of their enemies is on your map
  wait outside for up to a day. A letter tells you who is in the way and lets you send them home; if you do nothing they
  come in the hour the way is clear, or go home when the day is over. Hospitality's guests keep Hospitality's own question.
- **Requests and demands:**
  - An ally at war asks you to destroy an enemy town, for silver and friendship.
  - A strong, warlike neighbour gives you two days to pay tribute and offers a truce for a season in exchange. If you refuse, a reprisal may follow after at least five days.
  - Refugees from a nearby razed or starving town ask to lodge with you.
- **Your own diplomacy:** open *Diplomacy* from *Factions* or an eligible town's map gizmo. Eligible greetings on
  powered comms offer *Regional desk* with news and a follow button. With a route, the peace preview estimates
  payer, destination and ETA at opening. Odds require a cached goodwill cap. Sending rechecks payer and destination.
  An active envoy blocks another send to that faction. The answer comes on arrival. Refused gifts usually lose half.
  Treacherous hosts may keep it all and kill the envoy. Reopen for an updated ETA when available or track the envoy
  in *Region* or *Factions*. The desk may offer calls to arms, blood prices, tribute demands and hires. Its
  *Recent dealings* view lists dated goodwill adjustments RimWorld recorded with that faction.
  On the Regional desk, **Towns** lists the faction's Surface towns nearest your home, with a pin to follow one.
  From *Factions*, **Call on radio** sends a colonist to a stock comms console at your current Surface home.
- **Yearly fairs:** prosperous towns can hold a week-long warm-season fair. A nearby non-hostile town may give
  an estimated opening date. The fair restocks the market and improves prices.
- **Visitors bring their world with them:** people from a sacked, starving or warring town are shaken (and the
  hungry eat first), people from a fair are cheerful, and they tell your colonists about it. Old acquaintances
  greet each other, and at high goodwill a ruler may come along in person with a proposal: a trade pact, a war to
  join, leave to found a town near you, or a gift.
- **Known voices:** on an eligible merchant's or traveller's first visit, *Ask about home* gives a dated report
  when available. *Ask where they're from* gives their hometown. *Introduce colonist…* lets an eligible colonist
  attempt a greeting.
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
- **Colonists abroad:** the *Send abroad* button on a friendly town sends one of your colonists (a grown one, with
  someone else left at home) on a trip with a party of the colony. To a town that knows less than your colony, a good
  teacher (Intellectual or Crafting 6 or more) stays ten days and brings the town closer to a new age: it thinks better
  of you, its fame of you rises, and its raiders may one day carry better weapons. To a town that knows more, anyone can
  go and study the skill it is known for for fifteen days. While away the colonist is held as in a caravan (no work, no
  aging) and comes home hungry and tired. And when a war band marches on, or camps before, the town one of your
  colonists grew up in, and a caravan of yours could arrive in time, a letter asks whether to let them go: while there
  they make the town's defence stronger, may come back hurt or not at all, and the town and the colonist remember it;
  keep them here and they resent it for a season (setting *Colonists abroad*).
- **Bounties:** a town's warlord now rides out with one of its war bands at a time, and the band's inspect text and the
  march alert say who leads it. A faction at war with a hostile faction may put a price on a named warlord of it who rides
  near you (a letter says where they are): kill them, whether when they raid you or when a caravan of yours meets their band,
  and the poster pays by drop pod, with its goodwill. Take them alive and a letter asks whether to hand them over for the
  silver (their people will not forgive it), keep them, or deal with them as any other hostage; one who dies in your cells
  still pays, one who escapes leaves the price standing. The silver is set aside from the poster's treasury and goes back if
  the price lapses, the war ends or the target is lost; the Region page lists every price. A warlord on the road no longer
  leads a raid on you at the same time (setting *Bounties*).
- **War dead:** when a person of another faction you know by name (a warlord, a merchant, a visitor, a captive) dies and leaves a
  body, their people ask for it. Haul it into storage, pack it in a caravan and carry it to their town (the home town, or
  any town of theirs once that one is lost): a command there hands it over, even to an enemy, whose town takes a caravan with
  their dead under a flag of truce. Their town remembers it (its fame of you rises, and a grudge the death gave eases),
  they thank you only if the death was not your doing, a vendetta not yet ridden to avenge them is called off, and a blood
  feud sworn for them may be laid down (a child) or lose its return raids (a comrade). A rotting or dried body still counts;
  one butchered, burned, eaten or lost does not. Nothing is lost by keeping the body: the request lapses after sixty days
  (setting *Return the war dead*).
- **Family in the world:** someone who joins you from a real town may leave a parent there. The parent may come with
  that town's visitors to see them, and if the town is razed your colonist may lose them. In the People page you
  can invite a known parent to visit a colonist at their surface home. The invitation is open for 15 days while
  you wait for the town's ordinary visitors to set out. Departure starts a 20-day wait before another invitation
  to that parent. A reunion restarts the wait and gives the usual family memories.
- **Commissions:** a merchant who knows you may ask for goods their town is short of (medicine, cloth, components,
  …). The offer names the bundle, fixed payout, acceptance window and time to deliver. Deliver and the town's
  shortage eases and your name rises there. A merchant heir may arrive to honour an open commission.
- **Orders from merchants:** *Order from town…* by the trade search box lets you reserve surplus cloth, components
  or medicine from an eligible visiting merchant's town. The quote is fixed at a premium over the town benchmark.
  Pay if the merchant returns and you accept delivery. Orders lapse after 60 days (*Orders from visiting merchants*).
- **Handovers at a town:** use *Hand over the order* when your caravan brings a valid order's goods to an eligible town.
  *Trade requests read the world* favours towns and goods with shortages. With it on, filling a qualifying vanilla
  request raises fame and restocks goods the town tracks.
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
  a fight abroad, a refugee taken in), the dead too. *Colony deeds at places* links recent recorded deeds to their
  towns on the world map, where *Records* shows the dated deed. *Export legends* writes the world's history to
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
  may rise, going back to its old masters or breaking free. *Release town* lets it go on good terms. The town's *Goods*
  button asks it for one kind of goods in its next payment (or lets it keep them all); it sends only what it can spare,
  and silver only when it has none.
- **Stewardship:** open *Stewardship* on a live town with a valid tenure on record to see payments, shortfalls and
  recent care or unrest. Current holdings show the levy. Ended tenures show their outcome and date.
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
- **CaravanOptions (Continued):** with the supported build, *Chronicle → Markets → Routes* takes its speed and
  road-cost settings into account in the route estimates.
- **Giddy-Up 2 – Continued:** a recurring merchant can take over the trader's reserved mount when the handoff
  can be verified. Exercised with Giddy-Up 2.2.5.
- **Humanoid Alien Races:** raiders' upgraded weapons and town defenders' xenotypes respect race restrictions.
- **VFE Classical republics and other one-name factions:** a second faction of the kind gets a numbered name.
- **Combat Extended** (1.6 build on 1.7): upgraded raiders carry loaded guns and the spare magazines CE would give them, as far as their
  packs hold them, never single-use launchers; CE's faction strength applies to every raid once, when it arrives; a faction CE has broken
  sends no war band and is not picked for raids.
- **World Tech Level:** factions don't learn past the world's level; raiders' gear, new peoples, town xenotypes, tribute, orders and
  commissions stay within it.
- **Rim War, World Domination Experimental, The News: World Affairs, RimPacts:** not compatible; Living World says so each time the game starts, and in its settings.
- **Trader Ships, Faction Control, Empire Refactored:** each smoke-tested alone with the pinned builds, no errors from Living World; ship
  trades, faction counts and Empire colonies are not exercised.
- **November compatibility smoke:** the first six pairings introduced no new runtime errors. Five of six later
  pairings passed standalone, and the Giddy-Up handoff fix passed focused tests.
  [Compatibility test summary](docs/compat-hospitality-spaceports.md#november-compatibility-smoke).
- **DPA:** Living World's hot paths in the Modder tab. **RimHUD:** add "Living World" in its layout editor for a pawn's origin and story.
- Tested together (smoke, no errors from Living World; the known upstream errors are listed in docs/compat-hospitality-spaceports.md): VEF, VFE Empire/Tribals/Pirates/Deserters, VTE, VEE, VRE Saurid/Hussar, Smarter
  Visitors, Roads of the Rim, Map Preview.
- Other mods that replace the vanilla raid, trader or visitor incident workers: Living World detects them, keeps
  their behaviour, only skips the "travel on the world map" part, and names them in its settings and in the start-up letter.
- Odyssey: only surface settlements take part. Colonies off the surface get vanilla arrivals.
- Every subsystem can be switched off in the mod settings, including *Factions learn new ages* (off: no faction
  advances further; the ages already learned stay) and *Bandit camps* (off: no camp is made, those standing go home). *Reset faction tech levels* sets every faction back to its kind's
  age in the running save (a confirmation says what stays); it does not change the checkbox. To remove the mod from a running save, use *Prepare this save
  for removing the mod* in settings, then save. It switches off the simulation for that save and recovers colonists
  traveling with mod parties to the colony, a player caravan or safe world custody.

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
| `make release VERSION=x.y.z` | tags and publishes a release (see [Releases](#releases)) |
| `make clean` | removes build output |

### Publishing to the Steam Workshop

Run `make publish`. It builds the distribution, asks for your Steam login name once (remembered in the gitignored
`.publish.local`), and runs SteamCMD in the terminal, which asks for your password and Steam Guard code; the login
is cached for later runs. It uses a working `steamcmd` on `PATH`, or `STEAMCMD=/path/to/steamcmd.sh`, and otherwise
the `steamcmd/steamcmd` Docker image (no 32-bit system libraries needed). `make publish-dry` prints the Workshop VDF
and command without uploading. Set `CHANGENOTE` to override the changenote (default: the latest commit subject).
An access-denied failure usually means the account has not accepted the Steam Workshop agreement or does not own
RimWorld.

The first upload creates a public Workshop item and saves its ID in `Mods/LivingWorld/About/PublishedFileId.txt`.
Commit that file so future uploads update the same item.

## Releases

Versions follow [SemVer](https://semver.org): `vMAJOR.MINOR.PATCH`. A minor version is a feature release, a patch
version is fixes only; the first Workshop release is `v0.1.0`. The version lives in `<modVersion>` in
`Mods/LivingWorld/About/About.xml`, and [CHANGELOG.md](CHANGELOG.md) lists what changed.

Every release is a git tag and a [GitHub Release](https://github.com/UrekD/LivingWorld/releases) with the package
attached (`LivingWorld-vX.Y.Z.zip` and its `.sha256`). To use or roll back to an older version, download that zip and
unpack it into `RimWorld/Mods/`.

Maintainers: `make release VERSION=x.y.z` (from a clean `main` that matches its remote, with a CHANGELOG section for
the version) bumps `modVersion`, builds the package from a clean export of the release commit, tags, pushes, creates
the GitHub Release and uploads to the Workshop (the change note is the CHANGELOG section as Steam BBCode).
`RELEASE_ARGS='--dry-run'` prints every step and changes nothing (it only reads from the remotes); `--no-workshop`
skips the upload; `--retag` allows re-releasing the current `modVersion`. Re-running after a partial run skips the git,
export and GitHub steps already done and finishes a draft or incomplete GitHub release; pass `--no-workshop` if the
Workshop upload already succeeded.

To put an older version back on the Workshop: `tools/rollback-package.sh X.Y.Z` fetches and verifies that release into
`dist/rollback/vX.Y.Z/` and prints the upload command, which (from the repo root) is
`MOD_NAME=LivingWorld MOD_TITLE='Living World' CHANGENOTE='Rollback to vX.Y.Z' tools/publish-workshop.sh publish dist/rollback/vX.Y.Z Mods/LivingWorld`.
It also uploads the current `docs/workshop-description.bbcode`, so the Workshop description is not rolled back.

## Testing

`tools/autotest.sh [days] [plan]` starts a quick game with a fixed seed. It runs the given days as fast as possible,
saves and reloads halfway, checks invariants and prints `[LivingWorld:test] PASS|FAIL`. Plans:

| Plan | What it exercises |
|---|---|
| `normal` | storyteller raid, trade caravan and visitors as world parties, market probe, recurring figures, roads (caravan-built and NPC), world overlays, trade-route planner, save/load |
| `history` | 10 years of pre-landing history with yearly balance lines |
| `history-long` | 300 years of pre-landing history: falls, ruler deaths, collapses, tech loss and regain, the biggest faction's share, legends that outlive the chronicle's pruning, no dead ruler in office (`LIVINGWORLD_SEED`, `LIVINGWORLD_HISTORY_YEARS`) |
| `history-limit` | history of any length is safe: the `Never` stamps of the cooldowns, the 500-year clamp, the history scope |
| `deephistory` | the cases of the long history on a landed world: the chance of death, the per-kind fall rule and the client exception, ruler death in history and in play with no leaderless or dead-led faction, a forced collapse, eras, ages at the landing, legend text and culling, save/load of the new fields |
| `arrivals` | held merchants and visitors, invitations, reunion ownership, and save/load |
| `hospitality` | travelling guests, guest decisions, and invitations under Hospitality |
| `spaceports` | a built spaceport with Spaceports + Hospitality: shuttles land |
| `compat` | the mods that overlap most, by group: faction names, the adapters, landform and vehicle caravans, HAR restrictions, Combat Extended and World Tech Level, the conflict notice, Trader Ships, the DPA and RimHUD entries, the upstream-error filters (each group runs only when its mod is active) |
| `outposts` | Vanilla Outposts Expanded: no town is founded on or next to an outpost, outposts keep their tile in the territory and survive save/load, raids unaffected |
| `roadtrade` | a player caravan trades with merchants on the road |
| `traffic` | world traffic: NPC visits (launch, save/load, arrival, return, no leak), the gates and their random draws, the peaceful budget, the level multiplier, the road range, goodwill and Chronicle limits, the shared faith cap, and the injected faults (path budget, destination lost, a fault in the arrival); every plan also logs a `traffic` metrics line (live parties by kind, launches, path work) |
| `intercept` | a player caravan meets a war band (encounter maps need a windowed run: `RW_WINDOWED=1`) |
| `refugees` | a nearby disaster sends refugees (vanilla lodger quest, Royalty) |
| `demands` | tribute: refusing or ignoring it starts a vendetta, paying uses silver on the map and keeps that faction's raids away; war request rewards; per-save removal switch |
| `prisoners` | captives (ransom, death in captivity, release), visitors' pleas, mercenary contracts, kin, blood feuds (sworn, hunted, ended, avenged, blood price, warnings), careers (merchant princes, dread warlords, retirement) hostages (the shield, renewing offers, peace for a return, rescue and breakout, escape, sale, kidnap, save/load) colonists abroad (teach, learn, the call home), bounties (riders, posting, kill, hand-over, ends, save/load) and war dead (the request, the ask, the command, the return and what it eases, a feud laid down or softened, lost and lapsed requests, the way into enemy country, save/load) |
| `ages` | raider weapons of a faction's learned age, a faction advancing and its old ways splitting off, a new people arriving, a deposed house leading a breakaway, a frozen faction not advancing (day, capture, teaching), the tech reset and its population clamp |
| `diplomacy` | the colony's envoys: peace, tribute, call to arms (forced answers), and one envoy walking there and back; ruling houses; hiring a war band |
| `life` | a month on Peaceful with nothing forced (colonists kept fed): what visits, orders and pleas happen on their own |
| `townmaps` | real maps of one town in several states: size by tier, defenders, loot, sacked and starving, a faded scar |
| `agency` | holding conquered towns: the hold or raze choice, handover, tribute payments, rates and goods requests, gifts, unrest, revolt, release, save/load |
| `agencycore` | the same with Core only, no expansions |
| `agencyremoval` | saves with a held town prepared for removal (used by `tools/removal-check.sh`) |
| `faithsremoval` | saves with a faction holding a minor faith the mod added, prepared for removal or not, and the same world before the adoption (used by `tools/removal-check.sh`; Ideology) |
| `ambush` | a vanilla caravan ambush still makes its map |
| `load` | continues the last autotest save in a fresh process |
| `upgrade` | `tools/upgrade-check.sh [--days N] <old package>`: a save an earlier release made, and every long-played golden save under `.work/golden-saves/` (not committed), loads from the main menu (`-livingworld-loadsave=name`) and plays N days (default 15) in this build, with the checks of an upgrade |
| `stress` | full planet (about 900 settlements): performance per in-game day |
| `uitour` | `tools/uitour.sh`: windowed run with a screenshot of every page |

Run `LIVINGWORLD_TOUR_CAPTURE=1 tools/uitour.sh` to switch Development mode off after startup for gallery screenshots.

`tools/regression.sh` runs the main plans in parallel on the native Linux build. Every game takes one of five
machine-wide slots (`tools/rw-slot.sh`) and waits for free memory, so runs from several repositories share the machine.
It also runs the removal check (`tools/removal-check.sh`): saves with and without a held town, prepared for removal,
are loaded in a game without Living World.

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

## License

[PolyForm Noncommercial 1.0.0](LICENSE): free to use, modify and share for any noncommercial purpose; commercial use is
not allowed. Copies must keep the license and its `Required Notice` line, which credits UrekD. No warranty. This covers
the code in this repository only, not RimWorld or the third-party projects above.
