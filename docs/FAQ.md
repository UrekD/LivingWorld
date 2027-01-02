# Living World FAQ

- **Something happened:** [a letter waits for an answer](#do-i-have-to-answer) · [a raid was announced](#i-got-a-raid-warning-where-are-they) · [a raid came without warning](#why-was-there-no-warning) · [the traders stay away](#why-dont-traders-come-anymore) · [a colonist was kidnapped](#can-i-bring-a-kidnapped-colonist-home)
- **Change something:** [fewer letters, attacks or lines](#i-want-a-quieter-game) · [freeze or reset faction technology](#can-i-reset-factions-to-their-vanilla-tech-level) · [where the settings are](#where-are-the-settings) · [it lags](#the-game-lags--what-can-i-do)
- **Your save:** [add the mod](#can-i-add-it-to-an-existing-colony) · [update it](#are-my-old-saves-compatible-after-an-update) · [remove it](../README.md#upgrading-or-removing-the-mod) · [other mods](COMPATIBILITY.md) · [report a problem](#how-do-i-report-a-problem)

New here? Start with [your first year](guide/first-year.md).

## Letters and raids

### Do I have to answer?

No, but ignoring a letter can cost you. Check **Chronicle → Region → Open matters** for orders, demands and deadlines.

| The letter | What you decide, and what silence does | More |
|---|---|---|
| **An order from …** | You have a day to decide. **Sell now** if you have the goods. **Accept** gives you 20 days to get them ready. Ignoring or rejecting the offer costs nothing. | [Orders](guide/trade.md#when-you-owe-the-goods) |
| **Tribute demanded** | You have five days to pay. Silence counts as a refusal, and a raid may follow. | [Demands](guide/wars.md#requests-demands-and-aid) |
| **Ransom for …** | You have 42 days from the first offer before the colonist joins the captors' faction. The clock stops while the town's gates are shut or you have no surface home. | [Kidnapped colonists](guide/wars.md#kidnapped-colonists) |
| Two **Stand with …** buttons | Click either to preview the cost. Nothing happens until you confirm. Close the letter to stay out. | [Choosing a side](guide/wars.md#choosing-a-side-in-a-war) |
| **… is at war**, with **Stand aside** | **Stand with …** immediately makes your free town's enemy yours. If you don't answer within three days, you stand aside and the town resents it. | [Free towns](guide/rulers.md#tributaries-and-holding-conquered-towns) |
| **World news** | Nothing. It's only a digest. | [Letters and digests](guide/history.md#letters-digests-and-following) |

### I got a raid warning. Where are they?

Open [Groups on the move](guide/movement.md#turning-it-on) and select the band for its estimated arrival time. [How many fighters should I expect?](guide/wars.md#how-many-fighters)

- **Your caravan intercepted the band.** The raid is over, even if you lost.
- **“… turned back.”** Check whether you paid tribute or made peace while the band was marching. It may also have found no way onto your map. The message doesn't give a reason.
- **“… reached … but did not attack, and turned back.”** The game couldn't put together a group of attackers. If this happens again, send us a [report](#how-do-i-report-a-problem) with the message, the faction and the time.

### Why was there no warning?

Drop pods and raids from quests never give one. A raid on foot also comes at once if no enemy town can send it. The last sentence of the raid letter usually says why. [More about raids](guide/wars.md#raids-on-your-colony)

<a name="can-i-make-the-world-map-draw-less"></a>
<a name="how-do-i-change-how-busy-the-world-map-is"></a>

### I want a quieter game

All of these are in the [settings](#where-are-the-settings). Search for the name.

- **Fewer letters:** increase **Digest every … days**. Turning **World news letters** off also stops invitations to take sides between neighbours. A free town you hold can still ask for help.
- **Fewer attacks:** set **Danger from the world** to *as vanilla*. Enemies stop demanding tribute and raiding you for revenge. Your storyteller still sends raids, and bands already on the way still arrive.
- **No tolls on the road:** set **Bandit camp frequency** to 0×.
- **Fewer lines on the map:** set **Map detail** to *quiet*. The groups still travel. *Colony-focused* keeps the lines of groups that have stopped or are heading your way.
- **Fewer groups on the map:** set **World traffic** to *quiet*, or turn off **Towns send travellers to each other**.

## Installing

### How do I install the mod?

Subscribe on the [Steam Workshop](https://go.urek.eu/lw) or [unpack the ZIP from GitHub](../README.md#building-and-older-versions). In **Mods**, put Harmony first. **Use a copy of your save.**

### Can I add it to an existing colony?

Yes. To keep Biotech pollution, turn off [The land recovers](guide/settings.md#expansions) before loading. Records start when you add the mod. Existing colonies skip the welcome letter and the 30 years of history. [Start with the quill](guide/first-year.md#already-landed) on the bottom bar.

<a name="settings-at-a-glance"></a>

### Where are the settings?

Open **Options → Mod options → Living World**. You can search by name or topic. A grey row says what it needs. The [settings guide](guide/settings.md) lists what each one does and how it starts.

### What if I have both the Workshop version and a local copy?

Enable only one of them and start the game again. With two, the simulation can stop, and the main menu warns you. Don't save while both are active.

## Saves, compatibility and removal

### Are my old saves compatible after an update?

Yes, back to 0.5.2. Make a backup first.

**Coming to 0.22 or 0.22.1:**

- With Biotech, polluted land slowly recovers, also in a game you already play. To keep the pollution, turn off [The land recovers](guide/settings.md#expansions) in the main menu before you load the save, or at least before you unpause. Turning it off later doesn't bring the pollution back. If the row is grey and names World Pollution Decay, that mod decides.
- Colonists already away as fighters get the new odds. Their gear and health on the day of the battle count.
- **Why?** has no reasons for older wars and raids. Older wars don't ask you to take a side, and prisoners who left earlier aren't listed.

**Coming from a very old version:** check **History before landing**, **Visitor recollections** and, inside the save, **Frontier expeditions**. Your old choices may be gone.

**Going back:** load the save from before the update, with the version that made it. An older version can't safely load a newer save.

### Can I remove the mod mid-save?

Yes, in [three steps](../README.md#upgrading-or-removing-the-mod). **Prepare this save for removing the mod** sends travelling colonists home and returns silver that is out with an envoy. It ends contracts, requests and invitations, and clears the mod's letters and memories. Kidnapped colonists stay on RimWorld's own list of captives, but their towns no longer offer a ransom.

### Can I just disable the mod without preparing?

You can lose people, bodies and silver that are on the road, and even a town you're defending. Already done? Enable the mod again and load your last save from before that.

### What if preparation stops?

Keep the mod enabled. You keep anything already returned. Fix the problem named in the message, then press **Prepare this save for removing the mod** again.

- Bring everyone out of a town you're defending.
- Make room at home or in a caravan for silver, or at home for a body.
- Wait for freed colonists to reach home. After three days you can retry even if they're still away.
- If a definition is missing, enable the mod it belongs to again.

The message also names anyone the game still counts as kidnapped.

### Can I switch back on after preparing?

Yes. In the loaded game, choose **Switch Living World back on for this save**. Cancelled deals and lost memories don't come back.

### Which mods are known not to work with Living World?

Other world simulations, such as Rim War and World Domination 2.0. Use one per save. [The table of mods](COMPATIBILITY.md) has the rest.

### A mod I use fails with MissingMethod errors — is that Living World?

Usually not. Look for a 1.7 update of the mod the error names. If Living World is in the error too, [tell us](#how-do-i-report-a-problem).

### How do I report a problem?

Press **Write a report** at the bottom of the settings. It works in the main menu too. Attach the file to an [issue on GitHub](https://go.urek.eu/lw-bug) or a comment on Steam, and say what you did before it happened. [What's in the file](guide/settings.md#diagnostics) · The mod sends nothing by itself.

## Performance

### How much does it cost?

On a four-core laptop with about 120 towns, the daily update took 4.6 ms on average. The longest took 49 ms on the day of landing and 23 ms after that. Generating 30 years of history took four seconds. Groups moving on the map cost a little extra.

We measured this over 60 days on 29 December 2026, with a test build of 0.19, all DLCs and no graphics or other mods. Larger planets have more towns and need more time.

### The game lags — what can I do?

Try these in order. We haven't measured how much each one helps.

1. Lower **Party limit** from 40. At zero no groups set out, and raids come without marching.
2. Set **World traffic** to *normal* or *quiet*.
3. Set **Bandit camp frequency** to 0×.

### How do I report lag?

Turn on **Performance log** and play for a day in the game. Attach the file named under the switch. To stop it, [untick it and restart](guide/settings.md#diagnostics).

## Trade and visitors

### Why don't traders come anymore?

- Look under **News → Involving you** and [Groups on the move](guide/movement.md). A caravan can need two days, and then it waits outside until your enemies are gone.
- Look at the towns. Their gates may be shut by plague, or you [took the other side](guide/wars.md#choosing-a-side-in-a-war) in their war.
- **World traffic** only changes trips between towns. To bring more traders to you, build a road, make friends nearby or play with [The Reeve](guide/trade.md#the-reeve). You can also call a faction by radio and ask for one.

### Why has a town stopped trading most goods?

- **Plague:** after three days a town shuts its gates and takes only food and medicine.
- **[Infected meals](guide/trade.md#infected-meals):** the town may refuse your food for 60 days.
- **[Hard drugs](guide/trade.md#hard-drugs-and-medicine):** the town may have banned them. Take them out of saved deals too.
- **No visits at all:** you took the other side in its war. That ends with the war, or when you press **Step back** on the war's card.

### Why have I had no orders, road contracts or bounties?

They start after your first 15 days. You can [order goods or offer your own](guide/trade.md#merchants-at-your-door) from the first day.

### Will the same merchant come back for an order?

Maybe. Keep the whole order together at one home until the order runs out, about 20 days after the due date. Then you lose no standing if nobody comes. You can also [bring it to the town](guide/trade.md#when-you-owe-the-goods).

### Where do I invite guests or hire fighters?

Living World has three things that sound alike:

- **Invite** asks [a colonist's parent](guide/history.md#visitors-and-family) to visit.
- **Hire a war band** pays a faction to [attack an enemy town](guide/wars.md#sending-an-envoy).
- A [fighter contract](guide/history.md#sending-a-colonist-away) sends one of your colonists away to fight.

For guests from Hospitality or recruits from Mercenaries For Me, look for those mods' options at the comms console.

### Can my caravan be attacked on the world map?

Yes, if major threats are on. Enemy bands can [ambush it](guide/wars.md#raids-on-your-colony), and bandits may ask for a [toll](guide/wars.md#bandit-camps). **Stop here** costs nothing and lets you take another way, but it cancels road work.

### Is there a bandit frequency setting?

Yes, [**Bandit camp frequency**](guide/settings.md#war-and-defence). At 0× the camps go home.

## People and faith

### Can I bring a kidnapped colonist home?

Yes, if a message named the town that holds them. After three days or more the town may ask for a ransom. You can pay, make peace or [attack the town](guide/wars.md#kidnapped-colonists). **Region → Open matters** shows how long you have.

### Where are my colonists' families?

**Chronicle → People** lists known parents, their visits and [what you need to invite them](guide/history.md#visitors-and-family). Not every recruit has a parent in the town they came from.

### Where do colonists go when they leave?

They may [walk home](guide/history.md#people-from-a-town). **People** lists former colonists and the prisoners who left you, normally the last 12. **Groups on the move → Visitors** shows who is still on the way.

### Can I avoid caravanning to return the dead?

Yes. Select the body at your home. It must be unburied and not forbidden. **Ask kin to collect** is free and needs peace with their faction. **Hire courier** needs a visiting trader from a third faction. [Fees and risks](guide/trade.md#couriers-returning-the-war-dead)

### Does my ideoligion spread to other towns?

Yes, through converts who go home and colonists who move there. Trade and gifts don't spread it. You need Ideology, **Faiths spread between towns** and **Your ideoligion spreads**. [Rulers may object](guide/rulers.md#your-ideoligion-in-their-towns).

### Does converting a prisoner before releasing them do anything?

Yes. Each convert wins over about eight people in 15 days, but only once. Any release also eases the faction's grudge, and the prisoner may come back with a gift.

## The world map

### What do the world map icons mean?

The [icon key](guide/movement.md#icons) is in the chapter about groups on the move. A red square with a white bar on a town means its gates are shut. A claw means [an attack](guide/wars.md#attacks-by-animals-insects-and-mechanoids) is coming.

### What are the marks next to the moving groups?

They tell friends from enemies. The small button beside the overlay picker switches them off and on. [More](guide/movement.md#what-you-see-on-the-map)

### Can I move the legend?

Yes, drag its title. You can [resize the list and reset both](guide/movement.md#moving-and-resizing-the-list).

### What are the experimental settings?

[Robbery reports and dated road history](guide/settings.md#experimental) start off, visitor recollections start on. The two [diagnostic switches](guide/settings.md#diagnostics) are in the same group.

## Factions and technology

### Is there a toggle to stop factions from advancing technologically?

Yes. Turn off **Factions learn new ages**. Factions keep what they know and learn nothing new. **Chronicle → Factions** shows how far each one is.

A new age takes a faction six to seven years, or about three if it trades a lot with advanced neighbours. Taking a more advanced town gives a fifth of an age. Hunger slows it down. No faction gains more than two ages or goes beyond Ultra. [World Tech Level](https://steamcommunity.com/sharedfiles/filedetails/?id=3414187030) can lower that limit.

### Can I reset factions to their vanilla tech level?

To freeze technology at its current level, turn off **Factions learn new ages** in **Options → Mod options → Living World**.

To undo advances, **back up your save first**. Resetting is permanent and towns that can no longer feed everyone lose population immediately. During play, choose **Reset faction tech levels** in the same settings. Leave learning off to prevent new advances. [What the reset changes](guide/settings.md#looking-after-a-save)

## Territory, renown and deeds

### How does territory work?

Towns claim the land around them. Large towns and capitals reach farther, and the nearest town wins. Your colony claims one step, plus one for each tier of renown. An outpost or a bandit camp holds only its own tile. The borders overlay shows it all. [What borders do](guide/settings.md#towns-and-borders)

### How is renown counted, and what does it do?

News about your colony earns 3 points if it's major, 2 if it's notable and 1 if it's minor.

| Points | Reputation |
|---|---|
| 0–9 | Unknown |
| 10–29 | Known to neighbours |
| 30–69 | Known in the region |
| 70–149 | Renowned |
| 150+ | Legendary |

With each tier your land grows by a step and friendly neighbours visit 10% more often. A visiting merchant is also more likely to bring an order: the chance starts at 50% and rises by five points.

These earn nothing: tolls, kidnappings and returns, taking or leaving a side, people who leave quietly, ordinary prisoners and tribute you receive.

### What counts as a deed?

Something people will talk about. **Legends → The colony** keeps the last 200.

- **War:** killing a known warlord, breaking a siege or a bandit camp, ending a feud, arming both sides, losing an ally who came to help.
- **Peace:** sheltering a refugee, returning the dead, building a road, finishing a contract, speaking at an audience.
- **Abroad:** serving, teaching or studying in a friendly town.

Ordinary fights don't count, and neither does crafting, not even a legendary weapon.

### Where can I read what the mod's numbers mean?

Open **Glossary** under the search box in the settings.

## About the mod

### How is this different from World Domination 2.0, Rim War and Hegemony?

In Living World your colony and your storyteller stay in the centre. Towns have a history, and people remember what you did. You can hold a few towns, but you can't command armies or build outposts, and there is no new way to win.

The others, going by their Steam pages (29 December 2026, Rim War 2 January 2027):

- [World Domination 2.0](https://steamcommunity.com/sharedfiles/filedetails/?id=3680501610) (1.6 and 1.7) has outposts, fog of war, town tiers and empires that compete with you. It needs Vanilla Expanded Framework.
- [Rim War](https://steamcommunity.com/sharedfiles/filedetails/?id=2222935097) (1.6) ties raids and trade to what the factions do. You can win the game by defeating a rival.
- [Hegemony](https://steamcommunity.com/sharedfiles/filedetails/?id=3825320105) (1.6 and 1.7) has territory, vassals, town buildings, supplies, treaties and armies you command. It needs Jaeger's Utility Framework.

### Do I need any DLC?

No. [Ideology, Biotech](guide/settings.md#expansions) and Anomaly add faiths, xenotypes, pollution and infected meals. With Royalty, people from a disaster nearby can come to you in a quest.

### Does it work in multiplayer?

It isn't supported, and nobody has tried it.

### Was it made with AI?

Yes. AI agents write the code, the text and the icons under one person's direction. Nobody has checked every line. [How it was made and tested](HOW-IT-WAS-MADE.md)
