# Living World FAQ

[Your first year](guide/first-year.md) · [Settings](guide/settings.md) · [Trouble with a save](#saves-compatibility-and-removal) · [Performance](#performance) · [Map icons](#what-do-the-world-map-icons-mean)

## Installing

### How do I install the mod?

Use RimWorld 1.7. Subscribe on the [Steam Workshop](https://steamcommunity.com/sharedfiles/filedetails/?id=3846875441) or copy the `LivingWorld` folder into `RimWorld/Mods/`. Enable Harmony and Living World in **Mods**, with Harmony first. **Use a copy of your save.**

### Can I add it to an existing colony?

Yes. The world starts recording when you add the mod. A colony that has already landed skips prehistory, even on day one. Only new worlds get the welcome letter.

<a name="settings-at-a-glance"></a>

### Where are the settings?

Open **Mods → Mod settings → Living World** or use the pause menu. **Search settings** accepts names and topics. Inactive rows explain what they need. The [settings guide](guide/settings.md) lists defaults and dependencies.

### What if I have both the Workshop version and a local copy?

Enable only one. Two copies can stop the simulation. Check the startup error for both folders and the main menu for a warning. Disable one in **Mods** or unsubscribe, then reload. Don't save with both active.

## Saves, compatibility and removal

### Can I remove the mod mid-save?

Yes. [Back up and prepare the save first](../README.md#upgrading-or-removing-the-mod). Preparation settles envoy balances, disbands parties and returns travelling colonists to a home, caravan or world custody. It ends contracts, requests and invitations, clears mod letters, memories and social log entries, and stops this world's simulation. Kidnapped colonists remain on RimWorld's captive list. Town ransom offers end.

### Can I just disable the mod without preparing?

You risk losing people, silver and bodies on the road. An open town defence map can turn into a ruin and cost a faction its last town. If you've already disabled Living World, re-enable it and reload the last save from before removal.

### What if preparation stops?

Keep the mod enabled. Completed transfers are final. Follow the message before retrying. Bring everyone out of a town defence, make room for silver at home or in a caravan, clear space at home for a body or restore missing definitions as needed.

Let freed colonists reach a surface home first. After three days preparation can continue without them. The message names anyone the game still counts as kidnapped.

### Can I switch back on after preparing?

Yes. In the loaded game choose **Switch Living World back on for this save**. Cancelled deals and lost memories stay gone.

### Are my old saves compatible after an update?

Yes, back to 0.5.2. Back up before updating.

**Coming to 0.22:**

- With Biotech, [polluted land starts to recover](guide/settings.md#pollution), also in a running game. To keep it, turn off **The land recovers** from the main menu before you load the save, or at least before you unpause. Turning it off later doesn't bring pollution back.
- Fighters already away get the new chances, with the gear and health they have at the battle. Contracts that were already running still strengthen the garrison by 40.
- Older wars and raids have no reasons under **Why?**. Wars already running offer no side. Prisoners who left earlier aren't listed and colonies that fell earlier get no entry.

**Going back:** load the save from before the update with the version that made it. Loading a newer save in an older version is unsupported.

**Coming from a very old version:** Existing worlds keep their past. Check *History before landing* and *Visitor recollections* if you had changed them. Defaults are now 30 years and on. Previously disabled bandit camps start at 0×. Check *Frontier expeditions* inside older saves.

For [v0.2.0](../CHANGELOG.md), an unresolved raid can cost a town its original levy, up to the smaller of its garrison and the raid points. If a duplicate passenger blocks recovery, restore a backup from before the duplication.

### Which mods are known not to work with Living World?

Rim War, World Domination 2.0 (formerly Experimental), The News: World Affairs and RimPacts conflict. Settings show them in red. A letter appears once per changed conflict list. Nothing switches off automatically. Hegemony also overlaps. It's untested together and triggers no warning. Use one world simulation per save.

Other mods can take over incidents or change guest handling. Check [compatibility](../README.md#compatibility) if invitations, walking groups or the choice of a trader's town disappear.

### A mod I use fails with MissingMethod errors — is that Living World?

Check for a 1.7 update to the mod named in the error. A 1.6 build can call a method that no longer exists. If Living World appears in the stack trace, include it in your report.

### How do I report a problem?

Choose **Write a report** at the bottom of the settings, even from the main menu. Attach the text file to a [GitHub issue](https://github.com/UrekD/LivingWorld/issues) or Workshop report. [Here's what it contains](guide/settings.md#diagnostics). Nothing is sent automatically.

## Performance

### How much does it cost?

In a 60-day run, daily world updates averaged 4.6 ms. The longest took 49 ms on landing day and 23 ms thereafter. Generating 30 years took four seconds. A separate first day after loading took 100 ms including code compilation. Group movement costs extra. Larger planets usually have more towns to process.

These are measurements of 0.19.0-rc4 on 29 December 2026. A four-core Windows laptop with 16 GB ran without graphics, other mods, games or builds. It used all DLCs, default settings, 30% coverage and about 120 towns.

### The game lags — what can I do?

Try these [settings](guide/settings.md#scale) in order. Their individual effects haven't been measured separately.

1. Lower **Parties on the map at most** from 40.
2. Set **World traffic** to *normal* or *quiet*.
3. Set **Bandit camp frequency** to 0×.

Shorter history speeds up new worlds only.

### How do I report lag?

Enable **Performance log**. Play through a game day and attach the CSV shown under the switch. [Untick and restart](guide/settings.md#diagnostics) to stop logging.

## Common questions

### Why has a town stopped trading most goods?

Check **Town** for [plague](guide/settings.md#disease-and-treatment). After three days only food and medicine pass the gates. [Infected meals](guide/trade.md#infected-meals) can cause a 60-day food ban that outlasts the ten-day closure. For [hard drugs](guide/trade.md#hard-drugs-and-medicine), remove banned items even from saved deals. Medicine can still help.

If all visits are blocked, check whether you [took the other side](guide/wars.md#choosing-a-side-in-a-war) in a war. Its merchants stay away too until the war ends or you choose **Step back** on the war's card.

### Why have I had no orders, road contracts or bounties?

Offers begin after your first 15 days. You can [offer or order goods yourself](guide/trade.md#merchants-at-your-door) from day one.

### Why don't traders come anymore?

- Check **News → Involving you** and [Groups on the move](guide/movement.md). A distant caravan can be two days away and then wait outside for enemies to leave. [Departure messages](guide/trade.md#waiting-for-a-visit) cover only some journeys.
- Check town gates, war commitments and Geological Landforms. Bandits can rob merchants between towns but spare traders heading for you. If a group can't march, an ordinary trader event can still fire.
- **World traffic** changes trips between towns. To attract visits, build a road, improve your local reputation or try [The Reeve](guide/trade.md#the-reeve). To request a trader, call a faction by radio.

### Will the same merchant come back for an order?

Possibly. Check **Region → Open matters**. Keep the whole order at one home by the due date. If you can reach the town, [deliver it by caravan](guide/trade.md#when-you-owe-the-goods). Having the goods ready when the order lapses protects your standing.

### Where do I invite guests or hire fighters?

Living World's **Invite** is for [a colonist's parent](guide/history.md#visitors-and-family). **Hire a war band** appears on an enemy town or under [Diplomacy](guide/wars.md#sending-an-envoy) and pays for an attack there. A [fighter contract](guide/history.md#sending-a-colonist-away) sends one of your colonists away. For Hospitality guests or Mercenaries For Me recruits, check those mods' comms console options.

### Where are my colonists' families?

Check **Chronicle → People** for a known parent, their visits and [invitation requirements](guide/history.md#visitors-and-family). A recruit can come from a town without leaving a parent there.

### Can I bring a kidnapped colonist home?

If a message names a town, check **Region → Open matters**. A ransom offer can come after three days. You have 42 days from that offer. Shut gates or losing all surface homes pause the clock. [Peace and rescue](guide/wars.md#kidnapped-colonists) can also bring them home.

### Where do colonists go when they leave?

They may [walk home](guide/history.md#people-from-a-town). Check **People** for former colonists. It also lists prisoners who were ransomed, returned for peace or escaped since 0.22, normally the last 12. **Groups on the move → Visitors** shows those still on the way.

### Does my ideoligion spread to other towns?

Converted people and departing colonists can carry it home. Trade and gifts won't. You need Ideology outside classic mode, *Faiths spread between towns* and *Your ideoligion spreads*. [Rulers may intervene](guide/rulers.md#your-ideoligion-in-their-towns).

### Does converting a prisoner before releasing them do anything?

A new convert can win over about eight people in 15 days. Releasing the same person twice adds no converts. A release eases the faction's grudge even without conversion. A freed captive may return with a gift.

### What do the world map icons mean?

A red square with a white bar on a town means the gates are shut. Select the town to see why.

Use the last column for permanent enemies regardless of technology. A claw over a town warns of [an attack](guide/wars.md#attacks-by-animals-insects-and-mechanoids).

| Group | Industrial or higher | Tribal or medieval | Pirates and permanent enemies |
|---|---|---|---|
| War band | Two shields | Crossed spears | Paw print |
| War band led by a warlord | Helmet with antenna | Feather headdress | Wolf's head |
| Small raiding party | Axe | Bow and arrow | Claw marks |
| Raiders going home | Bandaged helmet | Quiver | Curled wolf |

A raid with fewer than three estimated fighters or fewer than 300 raid points marches as a small raiding party.
For colours and destinations, see [Groups on the move](guide/movement.md).

| Other icons | Meaning |
|---|---|
| Bandana | Bandits on the road or in camp |
| Money bag | Merchants, between towns and heading to your colony |
| Coffin on a stretcher | A hired courier. On the way home they show as merchants again. |
| Parcel | A tribute convoy from a town you hold |
| Coffin with a sprig | Kin collecting a body or mourners visiting a grave |
| Bundle on a stick | Survivors of a fallen town |
| Two figures | Visitors, pilgrims and riders escorting a guest heir |
| Flag | An envoy. Your own envoy staying abroad shows as "Staying" in the legend |
| Tent | Settlers founding a new settlement |
| Cyan pack animal / pale-blue wagon | Your caravans / other caravans, in the legend |
| Blue pods, shuttles, gravships | Transport pods, Imperial shuttles, passenger shuttles and gravships (vanilla flights) |

### What are the marks next to the moving groups?

They show friends and enemies. The small button beside the overlay picker toggles them. See [the map key](guide/movement.md#what-you-see-on-the-map) for styles and unmarked groups.

### Can I move the legend?

Drag its title. Resize the movement list from its lower right. [Reset legend position](guide/movement.md#moving-and-resizing-the-list) restores all legends.

### Can I make the world map draw less?

Use **Map detail → Quiet** to hide destination lines or **Colony-focused** to keep lines for stopped groups and those heading near home. **Current** restores all available lines.

### How do I change how busy the world map is?

Under [Scale](guide/settings.md#traffic-and-travel-times), change **World traffic**, **Parties on the map at most** or **Towns send travellers to each other**.

### Can my caravan be attacked on the world map?

Yes. With major threats, hostile bands can [ambush your caravan](guide/wars.md#raids-on-your-colony). Bandits may demand a [toll](guide/wars.md#bandit-camps). **Stop here** lets you reroute for free but cancels road work.

### What are the experimental settings?

[Robbery reports and dated road history](guide/settings.md#experimental) start off. Visitor recollections start on. [Diagnostics](guide/settings.md#diagnostics) shares that group.

## Factions and technology

### Is there a toggle to stop factions from advancing technologically?

Turn off **Factions learn new ages** for all saves. Factions keep their advances and stop learning, including from teachers. Turn it on to resume. **Chronicle → Factions** shows levels and progress.

At ordinary prosperity an age takes roughly six to seven years. Heavy trade with advanced neighbours can cut it to three. Taking a more advanced town gives a fifth of an age. Famine slows learning. Factions gain at most two ages and never advance past Ultra. [World Tech Level](https://steamcommunity.com/sharedfiles/filedetails/?id=3414187030) can lower that limit to the world's level, never below a faction's starting age.

### Can I reset factions to their vanilla tech level?

Yes. **Reset faction tech levels** in a running game is [permanent for that save](guide/settings.md#looking-after-a-save). Also disable learning to keep them there. Technology helps production, battles and diplomacy. At standard danger, groups of at least five humanlike raiders can bring upgraded weapons.

## Bandit camps

### Is there a bandit frequency setting?

Search for **Bandit camp frequency**. At 1× the limits are two near colonies and six worldwide. Available towns and space on the map matter too. [Set it to 0×](guide/settings.md#war-and-defence) to send camps home without changing storyteller raids.

## Territory, renown and deeds

### How does territory work?

Towns claim passable land. Large towns and capitals reach farther. The nearest claim wins. Your colony reaches one step plus its renown tier. Outposts and bandit camps hold one tile each. Use the borders overlay to see [settlement limits and rivalries](guide/settings.md#towns-and-borders).

### How is renown counted, and what does it do?

Eligible colony news earns 3 points for major, 2 for notable and 1 for minor events. Tolls, kidnappings and returns, choosing or leaving a side, quiet departures, ordinary prisoners, tribute received and colonists going home give none.

| Points | Reputation |
|---|---|
| 0–9 | Unknown |
| 10–29 | Known to neighbours |
| 30–69 | Known in the region |
| 70–149 | Renowned |
| 150+ | Legendary |

Each tier extends your reach, increases friendly neighbour visits by 10% and adds five percentage points to the 50% chance of a commission on an eligible visit.

### What counts as a deed?

**Legends → The colony** keeps the last 200 deeds. Examples include slaying a named figure, breaking a siege or bandit camp, ending a feud, serving, teaching or studying abroad, speaking at an audience, sheltering a refugee, returning the dead, losing an ally who came to help, building roads, finishing contracts and arming both sides. A group deed names each participant. Ordinary fighting and crafting even legendary gear earn none.

### Where can I read what the mod's numbers mean?

Open **Glossary** under the settings search box. Hover over goodwill in diplomacy, a hired band's strength or the relations scale for short explanations.

## Returning the war dead

### Can I avoid caravanning to return the dead?

Yes. Select the unburied, unforbidden body at your surface home. Use **Ask kin to collect** at peace or **Hire courier** with a visiting third party at peace with both sides. Compare [fees, risks and credit](guide/trade.md#couriers-returning-the-war-dead).

## About the mod

### How is this different from World Domination 2.0, Rim War and Hegemony?

Based on their Workshop descriptions on 29 December 2026, the other three support RimWorld 1.6 and 1.7.

- [World Domination 2.0](https://steamcommunity.com/sharedfiles/filedetails/?id=3680501610) offers outposts, fog of war, town tiers and competing empires. You can restore storyteller raids for individual factions it controls. Needs Harmony and Vanilla Expanded Framework.
- [Rim War (Continued)](https://steamcommunity.com/sharedfiles/filedetails/?id=3652981330) ties raids and trade to faction activity. Scout, ally or weaken rivals. Defeating a rival can win the game.
- [Hegemony](https://steamcommunity.com/sharedfiles/filedetails/?id=3825320105) offers territory, developed vassals, town buildings and supplies, treaties and armies you command. Needs Harmony and Jaeger's Utility Framework.
- Living World keeps the colony and storyteller central. Towns have histories and people remember your actions. You can hold towns. There are no player outposts, commandable armies or new victory condition. [Danger from the world](guide/settings.md#danger-and-time) controls extra raids.

### Do I need any DLC?

No. Core and Harmony suffice. [Expansions](guide/settings.md#expansions) add faiths, xenotypes and pollution. Anomaly adds infected meals. Royalty can bring lodgers from a nearby disaster on a quest naming their town.

### Does it work in multiplayer?

Multiplayer is unsupported and untested.

### Was it made with AI?

Yes. AI agents write code, text and icons under human direction. Most testing is automated. Nobody has checked every line. See [how it was made and tested](HOW-IT-WAS-MADE.md).
