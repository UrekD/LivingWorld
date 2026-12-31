# Living World FAQ

Questions players have asked, with answers checked against the code.

## About the mod

### How is this different from World Domination 2.0, Rim War and Hegemony?

All four put factions on the world map that send out groups, fight each other and change the world. This is what their
Workshop pages said on 29 December 2026. They change, so read them before you choose.

- **[World Domination 2.0](https://steamcommunity.com/sharedfiles/filedetails/?id=3680501610)** — You build an empire of
  outposts, scout a world hidden by fog of war, and compete with factions that try to take the world for themselves.
  Towns have tiers and types. It switches off the storyteller's raids for the factions it controls; you can turn them
  back on for each faction. RimWorld 1.6 and 1.7; needs Harmony and the Vanilla Expanded Framework.
- **[Rim War (Continued)](https://steamcommunity.com/sharedfiles/filedetails/?id=3652981330)** — Factions compete for
  power with war bands, scouts, settlers and caravans you see on the map. Raids and trade caravans come from what the
  factions do. You can ally with them or weaken them, and defeating a rival faction is a way to win. RimWorld 1.6 and 1.7.
- **[Hegemony - Faction Territories and Vassalage 2](https://steamcommunity.com/sharedfiles/filedetails/?id=3825320105)**
  — Territories and borders, vassals you develop and collect from, towns with buildings and supplies, treaties, and
  armies you can command. RimWorld 1.6 and 1.7; needs Harmony and Jaeger's Utility Framework.
- **Living World** — You run one colony, and the rest goes on without you. New worlds start with 30 years of history.
  Rulers, merchants and warlords are people who age, die and remember what you did. You can hold a town you conquered,
  but there are no outposts to build, no armies to command and no new way to win. The storyteller still sends its raids;
  the world can add some of its own unless *Danger from the world* is set to *as vanilla*. RimWorld 1.7 only; needs Harmony.

Use one of them per save. Each runs its own wars and its own towns.

### Do I need any DLC?

No. Living World runs with Core alone, and it is tested with and without the DLCs. Ideology adds the faiths of towns,
Biotech their xenotypes, and Anomaly the infected meals.

### Does it work in multiplayer?

No. It was not made for multiplayer and has never been tested in it.

### Was it made with AI?

Yes. AI coding agents write the code, the texts and the icons. One person sets the goals and decides what goes in and
what is published. Nobody has checked the code line by line. Most testing is automatic: the game runs by itself through
test plans. [How it was made and tested](HOW-IT-WAS-MADE.md) says what was checked and what was not.

## Installing

### How do I install the mod?

Subscribe on the [Steam Workshop](https://steamcommunity.com/sharedfiles/filedetails/?id=3846875441); Harmony is a
dependency and appears in the mod list automatically. Or copy the `LivingWorld` folder into your RimWorld `Mods`
folder and enable it there. Harmony must load before Living World, which the mod list handles. RimWorld 1.7 only.

This is a proof of concept, written by AI under human direction and tested in an automated harness and one short
play session: use a copy of your save.

### Can I add it to an existing colony?

Yes. Make a copy of the save first. *History before landing* only generates a back-history for new games; adding the mod to a save that has already
landed skips prehistory, and the world starts recording from then on.

### Where are the settings?

Open **Mods → Mod settings → Living World**. You can also get there from the pause menu.
Type a name or topic in **Search settings**. If a switch needs another setting, the row tells you which one.
See [every setting](guide/settings.md) for the full list.

### What if I have both the Workshop version and a local copy?

Enable only one. If both copies load, the world can stop changing. Living World names both folders
in an error at startup and warns you at the main menu. Disable one copy in the Mods menu or unsubscribe
from the Workshop version, then reload your save. Don't save while both are running.

## Saves, compatibility and removal

### Can I remove the mod mid-save?

Yes. Make a separate backup first. The button at the bottom of the mod settings settles envoy balances
and returns travelling colonists to a home, caravan or world custody. It ends open contracts, requests
and invitations, disbands Living World's parties and removes the mod's letters, memories and social log
entries. Kidnapped colonists stay on the game's own list of captives. The town's ransom offer ends.
The simulation stops in this save only.

### Can I just disable the mod without preparing?

If you switch off Living World without preparing the save, you lose people, bodies and silver travelling
with its groups. In the mod settings, press **Prepare this save for removing the mod**, wait for the
“Living World is off” message, save under a new name, then switch the mod off. If you already switched
it off, turn it back on and load your last save from before removal.

If your people are on the map of a town they help against animals, bring them out before you prepare. The mod
refuses until then. Switched off with such a map open, the game takes the town for one you have destroyed: it
becomes a ruin, and if it was its faction's last, the faction is gone.

### What if preparation stops?

Keep the mod enabled. Completed transfers are final. Follow the message before trying again. You may
need a home or player caravan with room for silver, space at home for a body, or a missing definition
restored. If a freed colonist is waiting to return, let them reach a home on the planet's surface first.
After 3 days the preparation goes on without them and names them. The game then still counts them as kidnapped.

### Can I switch back on after preparing?

Yes. A prepared save offers **Switch Living World back on for this save** on the same settings page, and the
simulation resumes from the prepared state.

### Are my old saves compatible after an update?

Earlier saves keep their history. Updating the mod won't give an existing colony another 30 years of
events. Check *History before landing* and *Visitor recollections* if you had changed them. The defaults
are now 30 years and on. If you had switched bandit camps off, *Bandit camp frequency* starts at 0×.

The [changelog](../CHANGELOG.md) covers an exception for v0.2.0. An unresolved raid can cost its town
up to its original levy. If a duplicate passenger stops recovery, load an earlier backup.

Keep a backup before every update all the same. Going back to an older version of the mod with a newer save is not supported.

### Which mods are known not to work with Living World?

- Other world simulations: **Rim War**, **World Domination 2.0** (its older name was World Domination Experimental),
  **The News: World Affairs** and **RimPacts**. Living World switches nothing off for you, but lists each in red in its settings and sends a
  letter naming them; the letter arrives once per list of conflicting mods and comes again if the list
  changes. **Hegemony** also simulates the world. We have not tested the two together, and Living World does not warn
  about it; use one per save.
- If another mod takes over raids, trader arrivals or visitor groups, Living World leaves it in charge.
  Some groups may arrive without walking. You may lose the choice of a trader's town or the option to
  invite a parent.
- **Hospitality 1.1.8 and newer** changed internals Living World patches. Living World notices and adapts: since
  0.5.1 the guest adapter hooks Hospitality's rewritten members and re-checks after every rebuild. If a check
  fails (a member it cannot recognise, or a hook that is missing or was lost), the adapter turns itself off, with a
  warning.

### A mod I use fails with MissingMethod errors — is that Living World?

Usually not. Mods still built for 1.6 (for example *Don't Block Door* and *Use Bedrolls*) fail on 1.7 with
MissingMethod errors when the game calls a method they expect but 1.7 no longer has. That is the mod's version,
not Living World; check for a 1.7 update. Report it as a Living World bug only if Living World appears in the
error's stack trace.

### How do I report a problem?

Press **Write a report** at the bottom of the mod settings, in the main menu or in your game, and add the text file it writes
to your report on [GitHub](https://github.com/UrekD/LivingWorld/issues) or the Workshop page; nothing is sent by itself.

## Performance

### How much does it cost?

Once a day the mod works through the whole world. Over 60 days that took 4.6 ms on average and 49 ms at the longest, on
the first day after landing. After that day the longest was 23 ms. Generating the 30 years of history took 4 seconds.

Measured with 0.19.0-rc4 on 29 December 2026, on a four-core Windows laptop with 16 GB of memory and no other game or
build running: default settings, planet coverage 30%, about 120 towns, 30 years of history, all DLCs, no other mods,
without graphics. Moving the groups on the map comes on top and is not in these numbers. The first day after loading a
save takes longer, because the game compiles code then: 100 ms in one test on the same laptop. A larger planet has more
towns and costs more.

### The game lags — what can I do?

The cost is the world simulation itself and the number of groups on the map. The first three
settings help a running game most, in rough order; we have not measured each one alone:

- **Parties on the map at most** — a lower cap means fewer groups to move and simulate (default 40; at 40, peaceful
  merchant and traveller launches stop at 24 while war bands, settlers and envoys keep reserved slots). Raids,
  caravans and visitors to your colony come even when the map is full, up to five times the limit.
- **World traffic** — *quiet* and *normal* send fewer merchants and travellers between towns than the default
  *busy*.
- **Bandit camp frequency** — 0× means no camps; those standing go home.
- **History before landing** — A shorter history speeds up the start of a new game. It won't speed up
  a colony you're already playing.

### How do I report lag?

Turn on **Performance log** in the mod settings. It writes one line per in-game day to a CSV file in your
save-data folder: real seconds per day, average tick and frame cost, and time spent
in Living World, all map components, Spaceports and Hospitality. Send that file with your report; the log costs
almost nothing and stays on until you switch it off and restart.

## Settings at a glance

- To stop demands for tribute and new revenge or rescue raids, set [Danger from the world](guide/settings.md#scale)
  to *as vanilla*. Bands already on the road keep marching. Camps have their own [slider](#is-there-a-bandit-frequency-setting).
- To change how much news you get, choose [World news letters](guide/settings.md#news).
- For town growth, wars, trade and disease, see [World simulation](guide/settings.md#world-simulation).
  [Faiths and peoples](guide/settings.md#expansions) need the matching expansion.
- For a bug report or a slow game, see [Diagnostics](guide/settings.md#diagnostics).

## Common questions

### Why has a town stopped trading most goods?

Check its **Town** tab. With *Plague in towns* on, the gates shut three days into a plague.
You can still deliver food and medicine. A plea for other goods waits for the gates to reopen.

With Anomaly, a town can refuse to trade food for 60 days after an [outbreak from meals](guide/trade.md#infected-meals).
The food ban lasts longer than the ten days the gates stay shut.

If the town refuses only hard drugs, check for [a drug epidemic](guide/trade.md#hard-drugs-and-medicine).
Remove those drugs from the deal, even if you saved it before the ban. Medicine can still help.

### Why have I had no orders, road contracts or bounties?

None are offered in your first 15 days. You can still offer goods to visiting merchants and place orders yourself.

### Why don't traders come anymore?

Merchants can be on the road for up to 48 hours at the default travel limit, plus stops. Only a
caravan you requested or one from a town with an open order gives word on departure, and only for
trips of at least six hours. Look under **News → Involving you** for other expected arrivals.
A town with shut gates cannot send a trader. If no caravan can set out, the game can still send
a trader the usual way.

- **They are on the road.** *Groups on the move* in the world map overlay menu (or *News → World map overlay*)
  counts and lists every group; dashes connect them to known destinations.
- **Arrivals wait out a quarrel.** With a group of the traders' enemies on your map they wait outside up to a day;
  a letter names the blockers, says how to ask them to leave if there is a way, and lets you send the traders home.
- **Bandit camps** turn merchants between towns back or rob them. Traders heading to your colony are spared.
- **Geological Landforms**: a landform that keeps traders or visitors out keeps Living World's traders out too.
- **World traffic** on *quiet* or *normal* sends less town-to-town trade; the storyteller's incidents are
  unaffected.
- **Request trader** on a powered comms console lets you pick a town with *Requested caravans walk
  from a town* on. If the trip falls through, the request goes back to the storyteller.
- **Fame and roads:** towns where your name is good, and roads joining your colony, send merchants more often.

### Where are my colonists' families?

A colonist recruited from a real town may leave a parent there (about six chances in ten; needs *Notable people*,
applies to humanlike colonists of non-player factions, and uses a living vanilla parent of that faction instead of
generating a new one). The parent:

- is listed in **Chronicle → People**, with their status and visit history;
- may come along with that town's visitors for a family reunion — a letter, and a family thought for both;
- can be invited from the family row on **People** with *Parties on the world map* on. The child must
  be a free colonist on the surface. The town must be in range with open gates and a walking route.
  Its faction must be able to send visitors, at peace with you and at zero goodwill or better.
  Only one invitation can be open at a time. Wait 20 days after a reunion to invite that parent again.

What befalls the town befalls them: if it is razed, the parent may die there — the colonist gets the usual grief —
or flee to another town of their people. Colonists also remember their home town on their own: a razed, conquered
or plundered home shakes them, and helping one makes them glad.

### Can I bring a kidnapped colonist home?

If a message names the town, look under **Chronicle → Region → Open matters**. The first offer
comes after at least three days. Pay there or in the letter within 42 days of the offer, or
[rescue them](guide/wars.md#kidnapped-colonists). Shut gates or having no home on the planet
delay the first offer and pause the deadline. Even a release at peace can wait for the gates to open.
The *Hostages* switch only covers people you hold.

### Where do colonists go when they leave?

They may [return to their home town](guide/history.md#people-from-a-town) if their people still hold it.
They wait for shut gates to open. With *Notable people* on, check **People** for former colonists.

### Does my ideoligion spread to other towns?

Yes, through people. Someone you converted who goes home wins a few people of their town over, and so does a colonist who
goes to live there. Your trade and gifts do not carry it. Rulers of another faith may forbid it once it grows. See
[Your ideoligion in their towns](guide/rulers.md#your-ideoligion-in-their-towns). It needs Ideology outside classic mode,
and the settings *Faiths spread between towns* and *Your ideoligion spreads*.

### Does converting a prisoner before releasing them do anything?

Yes. They keep the ideoligion you gave them and win about 8 people of their town over in the next 15 days. Releasing the
same person again adds nothing. Living World remembers a released captive as one of their town's people (*Notable people* on): they may come back with a
later visit from that town, still following it, with a small gift. Releasing them also earns you a better name at home
and eases their faction's grudge, converted or not.

### What do the world map icons mean?

A red square with a white bar on a town means the gates are shut. Select the town to see why.

War parties have four different pictures for each kind of faction. The last column covers pirates
and other permanent enemies, whatever their technology.

| Group | Industrial or higher | Tribal or medieval | Pirates and permanent enemies |
|---|---|---|---|
| War band | Shield | Crossed spears | Paw print |
| War band led by a warlord | Helmet | Mask | Wolf's head |
| Small raiding party | Axe | Arrow | Claw marks |
| Raiders going home | Turning arrow | Quiver | Curled wolf |

A raid with fewer than three estimated fighters or fewer than 300 raid points marches as a small raiding party.
For colours and destinations, see [Groups on the move](guide/movement.md).

| Other icons | Meaning |
|---|---|
| Masked face | A bandit camp |
| Money bag | Merchants, between towns and heading to your colony |
| Coffin with motion lines | A hired courier. On the way home they show as merchants again. |
| Strongbox | A tribute convoy from a town you hold |
| Heart over a coffin | Kin collecting a body or mourners visiting a grave |
| Bundle on a stick | Survivors of a fallen town |
| Group of figures | Visitors, pilgrims and riders escorting a guest heir |
| Flag | An envoy; your own envoy staying abroad shows as "Staying" in the legend |
| Tent | Settlers founding a new settlement |
| Cyan / pale-blue figures | Your caravans / other caravans on the world map |
| Blue pods, shuttles, gravships | Transport pods, Imperial shuttles, passenger shuttles and gravships (vanilla flights) |

### What are the marks next to the moving groups?

They show friends and enemies. Neutral, unknown and hidden owners get no mark. The small button beside
the overlay picker turns the marks on or off. Choose badges, signs or underlines under *Group relation marks*.
The [map key](guide/movement.md#what-you-see-on-the-map) explains the symbols.

### Can I move the legend?

Yes. Drag any overlay legend by its title row; the movement legend also resizes from its bottom-right corner grip.
It starts folded: the kind list stays visible with the friendly and enemy mark rows, and the **key** button on the
title row reveals the rest of the key.
The placement is remembered in the mod settings and clamped to the screen; **Reset legend position** in the
settings (*News* column) puts every legend back.

### Can I make the world map draw less?

Yes. In the overlay menu, set **Map detail** to *Quiet* to hide destination lines or *Colony-focused*
to keep them for stopped groups and groups heading near you. *Current* restores all known destination
lines. These choices leave the number of groups and their journeys alone.

### How do I change how busy the world map is?

Under [Scale](guide/settings.md#scale), adjust **World traffic** for merchants and travellers,
**Parties on the map at most** for the total, and **Towns send travellers to each other** for visits
between towns.

### Can my caravan be attacked on the world map?

With major threats on, hostile war bands, small raiding parties and returning raiders of at least
30 strength can ambush you on your tile. After the first 15 days a camp can also ask for a
[toll](guide/wars.md#bandit-camps) one tile away. Pay, fight if you can or choose **Stop here** for free.
Stopping cancels road work. To fight you need an adult colonist able to stand and fight and free of
any mental break.

### What are the experimental settings?

[Robbery reports and dated road history](guide/settings.md#experimental) start off. You can turn
them on to read earlier records. *Visitor recollections* starts on. It lets visitors thank your
colony for helping their town.

## Factions and technology

### Is there a toggle to stop factions from advancing technologically?

Yes: **Factions learn new ages** in the mod settings. Turning it off freezes every faction where it is. Nothing
advances any more: not through prosperity or trade, not by taking a town from a more advanced faction, and not by a
colonist teaching at a town (that offer then says the faction cannot learn more now). Ages already learned stay in
effect, and the economy, battles and everything else carry on. Turning it on again lets factions learn from where
they stand. The setting applies to every save.

What else you should know:
- Learning is slow. A faction gains about one age in six to seven years at ordinary prosperity, and in about three
  years if it trades a lot with a more advanced neighbour. Taking a town from a more advanced faction gives a jump
  (a fifth of an age). Famine sets it back. A faction learns at most two ages past its kind and never past Ultra.
- The Chronicle's *Factions* page shows each faction's level, for example "Neolithic → Medieval", and how far it is
  toward the next age.
- With [World Tech Level](https://steamcommunity.com/sharedfiles/filedetails/?id=3414187030) active, no faction
  learns past the world's level.

### Can I reset factions to their vanilla tech level?

Yes: **Reset faction tech levels**, next to *Prepare this save for removing the mod* in the mod settings (open from a
running game). After a confirmation it sets every faction back to its kind's tech level and clears its progress toward
the next age. A higher level helps production, battles and diplomacy. With *Danger from the world*
at *standard*, some raiders may also bring a weapon of the new age if their group has at least five
humanlike raiders.

What happens:
- Towns that grew on the higher age can carry fewer people at the lower one. Each such town comes down to the size it
  can feed at once, so the change is one step and not years of famine.
- The reset does not touch the checkbox. With *Factions learn new ages* on, factions start learning again from their
  kind's level; to keep them there, turn it off too.
- Factions that split off to "keep the old ways" and new peoples stay, and a reset cannot be undone.
- With World Tech Level, factions are held to the world's level as before, never below their kind.

## Bandit camps

### Is there a bandit frequency setting?

Yes. Open **Mod settings → Living World** and look for the *Bandit camp frequency* slider. It
runs from 0× to 3× in quarter steps. It changes launch chances and the limits on active bands. At the default
1×, the limits are two near colonies and six worldwide. Available towns and party slots also matter.

Choose **0×** for no camps at all: those standing go home. The setting does not change the storyteller's raid schedule.

## Territory, renown and deeds

### How does territory work?

Every town claims the passable land around it, as far as its reach goes; the nearest claim wins, so borders form
where claims meet. Your own colony claims too, and its reach is one step plus your renown tier. With **Territory
and borders** on (the default): the *Borders* world map overlay shows the claims; factions whose lands touch grow
rivalrous faster; new towns are founded only on free land or their own faction's land, and no NPC faction founds a
town inside your colony's reach. Bandit camps and outposts hold only their own tile. Turning the setting off lifts
the founding limits and goes back to rivalry by distance alone.

### How is renown counted, and what does it do?

Renown sums the chronicle entries about your colony, weighted by importance: major 3 points, notable 2, minor 1.
Paying a toll, losing a colonist to kidnappers or getting them back earns no renown. Neither do quiet entries
about departures, ordinary prisoners, tribute received or colonists who went home.
The tiers: under 10 unknown; 10–29 known to neighbours; 30–69 known in the region; 70–149 renowned; 150 and above
legendary. Renown widens your colony's territory reach, makes neighbouring towns send merchants and visitors more
often (+10% per tier), and raises how often towns offer your colony commissions (a base 50%, +5% per tier; none in the first 15 days).

### What counts as a deed?

The *Legends* page lists your colonists' deeds — the last 200: slaying a named figure, breaking a siege, ending a
feud, breaking a bandit camp, mercenary work abroad, teaching or learning abroad, speaking at a ruler's audience,
giving refuge, bringing war dead home, an ally falling while aiding you, building roads or finishing road
contracts, and arming both sides of a war. Ordinary combat and crafting do not count: plain raids earn no deed,
and masterpieces and legendary items are not tracked. A deed earned together — breaking a bandit camp as a group,
speaking for home at an audience — is one colony entry naming every participant, and it shows in each participant's
record.

### Where can I read what the mod's numbers mean?

The mod settings have a **Glossary** button (under the search box): a window explaining renown, goodwill, unrest,
local scarcity, prosperity and strength in plain words. It also says what your name in a town, a free town, a war band,
a garrison, a blood feud and open matters are. The goodwill number on the diplomacy dialog, a hired band's
strength and the relations scale also carry short tooltips where they appear. This FAQ's *Territory, renown and
deeds* answers cover the same ground in more depth.

## Returning the war dead

### Can I avoid caravanning to return the dead?

Yes. Select the unburied, unforbidden body at your surface home. At peace with the bereaved faction,
choose **Ask kin to collect** for a free pickup. Or **Hire courier** from a visiting caravan whose
faction is at peace with both sides. See [returning the war dead](guide/trade.md#couriers-returning-the-war-dead)
for the settings, fees and credit for each choice.
