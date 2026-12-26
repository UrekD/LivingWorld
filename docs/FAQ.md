# Living World FAQ

Questions players have asked, with answers checked against the code.

## Installing

### How do I install the mod?

Subscribe on the [Steam Workshop](https://steamcommunity.com/sharedfiles/filedetails/?id=3846875441); Harmony is a
dependency and appears in the mod list automatically. Or copy the `LivingWorld` folder into your RimWorld `Mods`
folder and enable it there. Harmony must load before Living World, which the mod list handles. RimWorld 1.7 only.

This is a proof of concept, written by AI under human direction and tested in an automated harness and one short
play session: use a copy of your save.

### Can I add it to an existing colony?

Yes. *History before landing* only generates a back-history for new games; adding the mod to a save that has already
landed skips prehistory, and the world starts recording from then on.

### Where are the settings?

**Mods → Mod settings → Living World** (also reachable from the pause menu). Toggles sort A–Z by translated name
within each group, and each has a tooltip explaining it. A **Search settings** box at the top filters the rows as
you type; *clear* removes the filter. Rulers, basic prisoner tracking and aid have no individual switch.
To stop demands for tribute, set **Danger from the world** to **as vanilla**.

### What if I have both the Workshop version and a local copy?

Enable only one. RimWorld keeps both installable — the Workshop copy gets renamed to `urekd.livingworld_steam` —
but with both enabled Living World loads twice, which splits type identity and the def database: faction trait defs
fail to load and the world simulation can stop silently. Since v0.5 the mod catches this itself: one loud error
naming both folders at startup, plus a one-time main-menu dialog. If it happened, disable one copy (Mods menu, or
unsubscribe the Workshop version), then reload your save — do not save in that session.

## Saves, compatibility and removal

### Can I remove the mod mid-save?

Yes, through the button at the bottom of the mod settings: **Prepare this save for removing the mod**. It settles
envoy balances, recovers travelling colonists to a home, caravan or world custody, ends open contracts, requests and
invitations, disbands every party on the world map, removes the mod's letters, colonist memories and social log
lines, and switches the whole simulation off *in this save only*. Wait for the confirmation message
("Living World is off: …"), save the game, then disable or unsubscribe. Other saves keep your settings and their
simulation. Kidnapped colonists stay on the game's own list of captives. The town's ransom offer ends.

### What if preparation stops?

It refuses to finish while something still needs recovery — unpaid courier silver, a body without space at home, a
travelling colonist without a home to return to, missing definitions. The message says what is pending; fix it and
press the button again. If preparation never finishes, keep the mod enabled.

### Can I just disable the mod without preparing?

Don't. Only a prepared save is guaranteed to load without the mod: the save holds the mod's world parties, letters
and memories, and the preparation step is what removes them cleanly.

### Can I switch back on after preparing?

Yes. A prepared save offers **Switch Living World back on for this save** on the same settings page, and the
simulation resumes from the prepared state.

### Are my old saves compatible after an update?

Yes. Before a release, saves of the last versions are loaded and played on for 6 to 15 days, also saves made in the middle of
something: a raid on its way, a visit, an open letter, a merchant fetching a body. The saves come from the last
public versions, together with long-played saves of older ones. Settings are carried over. Upgrading *from v0.2.0* is the exception
the changelog calls out: an unresolved raid from that version can cost its town up to its original levy, and a duplicated
passenger halts recovery. If that happens, load a backup from before the duplication.

Keep a backup before every update all the same. Going back to an older version of the mod with a newer save is not supported.

### Which mods are known not to work with Living World?

- Other world simulations: **Rim War**, **World Domination Experimental**, **The News: World Affairs** and
  **RimPacts**. Living World switches nothing off for you, but lists each in red in its settings and sends a
  letter naming them; the letter arrives once per list of conflicting mods and comes again if the list
  changes.
- Any mod that replaces the three incident workers Living World swaps (raids, trader arrivals, visitor groups):
  Living World keeps their worker and reports it, but walking dispatch, trader town choice and family invitations
  may be unavailable.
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

### The game lags — what can I do?

The cost is the world simulation itself and the number of groups on the map. Levers, in rough order of effect:

- **Parties on the map at most** — a lower cap means fewer groups to move and simulate (default 40; at 40, peaceful
  merchant and traveller launches stop at 24 while war bands, settlers and envoys keep reserved slots).
- **World traffic** — *quiet* and *normal* send fewer merchants and travellers between towns than the default
  *busy*.
- **Bandit camp frequency** — 0× means no camps; those standing go home.
- **History before landing** — only affects world generation: long histories take minutes to generate (the dev-mode
  limit is 550 years; ordinary play caps at 100).

Path searches run against a time budget, so no single routing check can stall the game.

### How do I report lag?

Turn on **Performance log** in the mod settings. It writes one line per in-game day to a CSV file in your
save-data folder: real seconds per day, average tick and frame cost, and time spent
in Living World, all map components, Spaceports and Hospitality. Send that file with your report; the log costs
almost nothing and stays on until you switch it off and restart.

## Settings at a glance

One line each, in the order the settings window shows them. The in-game tooltips are the full story. The choice
rows (world news letters, world map overlay, map detail, group relation marks, danger from the world, world traffic) open a menu of their
choices with the current one ticked; a **Glossary** button under the search box explains the numbers and terms.

**World simulation** (checkboxes and one slider, A–Z):

- **Arms to the front** — weapons (and medicine, at half value) you sell or give a town whose faction is at war
  strengthen its defence by up to 20%; its enemies may hold it against you.
- **Arrivals wait out a quarrel** — merchants or visitors whose enemies are on your map wait outside up to a day
  instead of entering; a letter lets you send them home.
- **Bandit camp frequency** — pirates from a pirate town camp near colonies and roads, rob or turn back travellers, ask
  your caravans for a toll, and can be attacked by a caravan. The slider (0×–3× in 0.25× steps) sets launch chances and limits (default 1×: two
  bands near colonies, six worldwide); at 0× there are no camps.
- **Bounties** — a faction at war may pay for the head (or capture) of a named enemy warlord threatening you; a
  town's warlord sometimes rides out with one of its war bands.
- **Colonists abroad** — a colonist can teach at a friendly town that knows less, or learn at one that knows more,
  and may ask to defend their home town when it is attacked.
- **Conquest and razing** — settlements can be captured or destroyed and factions wiped out; also governs new
  uprisings.
- **Drugs sold to a town can hook it** — flake, yayo, go-juice and wake-up you sell or give a town hook some of its
  people. It works less, and with too many addicts it blames you and trades no such drugs with you until it is over.
  Medicine you sell or give there cures the addicts. Some of the people who come to you from there are addicts too.
- **Dynamic market prices** — trade prices follow each settlement's supply and demand (also scales some traders'
  stock and is required for new aid requests).
- **Faction diplomacy** — factions form alliances, declare war and make peace with each other.
- **Factions learn new ages** — factions can rise up to two ages past their kind's tech level; off freezes progress
  (ages already learned stay in effect).
- **Friends inside the walls** — captives you freed who live in a hostile town weaken its defence when you attack
  it; colonists with family or roots there take an attack on it hard.
- **Frontier expeditions** — prosperous factions scout far land and send settler columns to found towns 30–80 tiles
  away (experimental, off by default).
- **Hire war bands** — pay a faction already at war with one of your enemies to send a war band against one of
  their towns.
- **Hold conquered towns** — winning an assault on a settlement offers a choice: raze it, or hold it as a free town
  allied to you that pays tribute and may be asked to stand with you in war.
- **Hostages** — a warlord, ruler or ruler's kin in your cells keeps their town's war bands away; their people
  renew ransom offers and offer peace. Sending a rescue band needs *standard* danger and major threats on.
- **Military aid from real towns** — an ally answers a call for aid from a town near you (part of its garrison,
  never its last defenders) instead of from nowhere.
- **New settlements** — prosperous factions send settlers to found new towns.
- **Notable people** — leaders, warlords and merchants get their own history and can come back to your colony.
- **Orders from visiting merchants** — a visiting merchant can reserve goods from their town's spare stores for a
  later visit, paid at a premium when they arrive.
- **Parties on the world map** — merchants, war bands, settlers, envoys and tribute travel visibly on the world
  map.
- **Raids come from real settlements** — a storyteller raid sets out from a hostile town — as a raiding party when
  it is small (under 3 fighters or 300 raid points), as a war band otherwise — with a warning you can meet on the way.
- **Requested caravans walk from a town** — a requested trader caravan is sent from the town you pick and walks
  there with that town's goods.
- **Return the war dead** — a faction may ask you to return the body of one of theirs who died abroad; kin collect
  it free at peace, or you hire a visiting trader as a courier.
- **Roads** — trading towns build and keep roads; a road joining your colony brings their merchants and visitors
  more often and improves their opinion of you.
- **Road contracts** — a rich town near you that cannot build a road may pay your colony to build it.
- **Settlement economies** — towns grow, produce and consume goods, and starve or prosper.
- **Sieges and relief** — a war band camps a day or two before storming a town; your caravan on the camp can break
  the siege, and you are warned when an enemy marches on a friend.
- **Territory and borders** — settlements claim the land around them; rivalry, founding and settling follow the
  borders.
- **Town maps follow the world** — a town you attack gets a map built from its real state: size, garrison and loot.
- **Trade requests read the world** — special trade requests come from towns that are actually short of the good;
  filling one restocks the town and raises your name there.
- **Wars to take back lost towns** — a faction that lost towns it founded wars to get them back, including towns
  you hold.
- **Warfare between factions** — factions at war send war bands against each other's settlements.

**Expansions** (greyed out without the DLC):

- **Faiths spread between towns** *(Ideology)* — towns mix faiths that pull on relations and unrest; seen in the
  faiths overlay.
- **Peoples of the towns** *(Biotech)* — towns, and their raiders, guards, traders and visitors, mix xenotypes.

**News**:

- **World news letters** — off (chronicle only), digest, or every notable event.
- **Digest every … days** — every 1–15 days, with up to six items per digest. The default is 5 days.
- **World map overlay** — off, faction territory, war fronts, trade routes, prosperity, shortage (all goods or one
  commodity), faiths *(Ideology)*, or *groups on the move*.
- **Map detail** — how much extra the world map draws: current (every mark, the default and what the reset
  restores), quiet (no destination lines) or colony-focused (destination lines only for groups that
  have stopped or head somewhere near your colonies). Display
  only — it never changes news, counts or the simulation.

**Scale**:

- **Danger from the world** — *standard* by default. Choose *as vanilla* to stop new revenge and rescue raids,
  withdraw tribute demands and remove the advantages of better weapons, dread warlords and rulers' vows.
  Raids can still come from real towns and bands already on the road march on. Camps have their own slider.
- **History before landing** — years a new world simulates before you arrive (default 30, up to 100; 550 with
  developer mode and an exact entry field). 0 skips history.
- **Generate the history while choosing the landing site** — default on; off runs history after landing.
- **History time-lapse** — off, light (default) or full; only with the setting above. Light replays
  key events, full every one (light when the map redraws slowly), off shows only a progress window.
- **Years between redraws (Light)** — for Light, 1–50, default 5; a short history redraws more often, at least about eight times.
- **Show the estimated time remaining** — default on; beside the progress bar.
- **Parties on the map at most** — cap on every Living World party (default 40; slider to 300, typeable to 5,000
  with values above 300 experimental).
- **World traffic** — how often towns send traders and travellers to one another: quiet, normal, busy (default) or
  bustling scale peaceful launches ×0.5/×1/×2/×3.
- **Towns send travellers to each other** — friendly towns send small groups of travellers and pilgrims (a small
  goodwill nudge, seen on the world map).
- **World pace** — how fast the world changes: growth, trade, wars (25%–300%).
- **War bands reach you within N hours at most** — distant war bands force-march so a raid never takes longer than
  this (6–120, default 48).
- **Planned merchant travel limit in hours, excluding stops** — the planned walking time cap for merchants heading
  to you (6–120, default 48).

**Experimental**

- **Robbery reports on followed towns** — a followed town remembers robberies near your colony over the last seven
  days.
- **Dated road history rows** — a town's tab separates goods actually delivered along its roads from merchants who
  merely arrived there.
- **Visitor recollections** — on by default. Visitors can thank you for helping their town. Inspect a visitor
  to read what you did.

**Also in the *Experimental* group, sorted with those switches**:

- **Performance log** — one CSV line per in-game day in the save-data folder; send it when reporting lag.
- **Record runtime compatibility diagnostics** — records a compatibility trace (restart required to apply).

**Buttons**: **Write a report**, and in a running game **Prepare this save for removing the mod**, **Reset faction tech levels**, and
**Switch Living World back on for this save** once a save is prepared.

## Common questions

### Why have I had no orders, road contracts or bounties?

None are offered in your first 15 days. You can still offer goods to visiting merchants and place orders yourself.

### Why don't traders come anymore?

Merchants are real caravans now: they set out from a friendly town of the trading faction and walk to you on the
world map, up to the planned merchant travel limit (default 48 hours). Only caravans you requested or towns
with an open order give word of departure, and only for trips of at least six hours. Otherwise look under
**News → Involving you** for the expected arrival. If Living World cannot dispatch at all (parties off, the map
full, the faction not simulated or hostile to you, no fit town), the caravan arrives the vanilla way, so traders
never stop entirely. When none seem to come, check:

- **They are on the road.** *Groups on the move* in the world map overlay menu (or *News → World map overlay*)
  counts and lists every group; dashes connect them to known destinations.
- **Arrivals wait out a quarrel.** With a group of the traders' enemies on your map they wait outside up to a day;
  a letter names the blockers and lets you send them home.
- **Bandit camps** turn merchants between towns back or rob them. Traders heading to your colony are spared.
- **Geological Landforms**: a landform that keeps traders or visitors out keeps Living World's traders out too.
- **World traffic** on *quiet* or *normal* sends less town-to-town trade; the storyteller's incidents are
  unaffected.
- **Request trader** on a powered comms console lets you pick the sending town; if the walking dispatch falls
  through, the request returns to the storyteller's queue.
- **Fame and roads:** towns where your name is good, and roads joining your colony, send merchants more often.

### Where are my colonists' families?

A colonist recruited from a real town may leave a parent there (about six chances in ten; needs *Notable people*,
applies to humanlike colonists of non-player factions, and uses a living vanilla parent of that faction instead of
generating a new one). The parent:

- is listed in **Chronicle → People**, with their status and visit history;
- may come along with that town's visitors for a family reunion — a letter, and a family thought for both;
- can be invited by you: the family row on the People page has an invite action (the child must be a free surface
  colonist, the town must not be hostile or gone, and a walking route must exist; one open invitation at a time,
  with a cooldown after a reunion).

What befalls the town befalls them: if it is razed, the parent may die there — the colonist gets the usual grief —
or flee to another town of their people. Colonists also remember their home town on their own: a razed, conquered
or plundered home shakes them, and helping one makes them glad.

### Can I bring a kidnapped colonist home?

If a message names the town that took them, check **Chronicle → Region → Open matters**. After three days
the town asks a fixed price. Pay there or in the letter within 42 days, or [rescue them](guide/wars.md#kidnapped-colonists).
If nobody pays or frees them, they join the town's people.

### Where do colonists go when they leave?

If their people still hold their home town, colonists who give up, are banished or are left behind can go
back there. Look for them on **People** with *Notable people* on. Visitors may remember a banishment for
up to 30 days.

### Does my ideoligion spread to other towns?

Not from your colony, for now. "Faith" in Living World means an Ideology ideoligion: every town has its own mix, and it
moves through the town's rulers, its neighbours, trade between towns, pilgrims, settlers and conquest. Your colony is
not part of that, so your trade, gifts, guests and the towns you hold do not carry your ideoligion anywhere. If another
faction already follows the same ideoligion as you, it spreads through that faction's towns as usual.

### Does converting a prisoner before releasing them do anything?

It changes that person, not their town. As in the base game they keep the ideoligion you gave them after they leave.
Living World remembers a released captive as one of their town's people (*Notable people* on): they may come back with a
later visit from that town, still following it, with a small gift. Releasing them also earns you a better name at home
and eases their faction's grudge, converted or not. The town's mix of faiths does not change.

Letting converted people carry your ideoligion home is on the [wishlist](ROADMAP.md).

### What do the world map icons mean?

Party icons draw on the world map whenever parties exist, even with the overlay off, and the *Groups on the move*
legend counts groups by type with the same icons:

| Icon | Meaning |
|---|---|
| Masked face | A bandit camp (v0.3.1; camps wore the war band's crossed swords before). Also in the Movement legend and the camp's inspect pane |
| Crossed swords | A war band on the move — including bands sent to clear a camp; a besieging band wears it too |
| Crossed swords, dimmed | A raiding party on the move — a raid below the war band's bar (0.8) |
| Money bag | Merchants, between towns and heading to your colony |
| Coffin with motion lines | A hired courier on its outbound trip (v0.3.1); homeward it shows as merchants again |
| Strongbox | A tribute convoy from a town you hold (v0.3.1) |
| Heart over a coffin | A funeral party: kin collecting a body (v0.3.1) |
| Group of figures | Visitors and pilgrims from a town; the Movement legend also counts funeral parties under this type |
| Flag | An envoy; your own envoy staying abroad shows as "Staying" in the legend |
| Tent | Settlers founding a new settlement |
| Cyan / pale-blue figures | Your caravans / other caravans on the world map |
| Blue pods, shuttles, gravships | Transport pods, Imperial shuttles, passenger shuttles and gravships (vanilla flights) |

Dashes connect a group to its known destination, and opening a type in the legend jumps to its groups. In
Development mode the legend offers an extra *[DEBUG] Show internal movement* layer for intentions and pending
records.

### What are the marks next to the moving groups?

Since v0.5 a small mark beside a group shows your relation to its faction: a friendly mark for you or a known
ally, an enemy mark for a known hostile (v0.4's coloured ring outline is retired; neutral, unknown and hidden
owners get no mark). Three styles — badges, signs, underlines — plus off, switched in the mod settings under
*Group relation marks* (the row opens a menu of the styles, the current one ticked) and the world-map toggle button
turns the marks on and off with one click, remembering the last style. Display only — it never changes
news, counts or the simulation. With the overlay off or showing borders and at least one marked group on screen, a
one-line strip names the two marks in the chosen style; hovering it says groups without a mark are neutral or unknown,
and its × hides the strip for the session. The emphasis ring of a Region-row
jump and the Development-mode diagnostics keep their rings.

### Can I move the legend?

Yes. Drag any overlay legend by its title row; the movement legend also resizes from its bottom-right corner grip.
It starts folded: the kind list stays visible with the friendly and enemy mark rows, and the **key** button on the
title row reveals the rest of the key.
The placement is remembered in the mod settings and clamped to the screen; **Reset legend position** in the
settings (*News* column) puts every legend back.

### Can I make the world map draw less?

Yes: **Map detail** in the mod settings (*News* column, under the world-map overlay row), and since v0.5
also in the world-map overlay menu beside the overlay modes, with a reset. **Current** (default, what the reset
restores) draws every dashed destination line; **Quiet** drops the destination lines, keeping the labels, totals
and relation marks; **Colony-focused** keeps destination lines only for groups that have stopped or head somewhere
near your colony. All three are display only — news, counts and the simulation never change, and *current* has no
cap: it draws every group. The relation marks have their own setting (*Group relation marks*). In Development mode
an extra debug layer shows intentions and pending records.

### How do I change how busy the world map is?

How much moves is set by the simulation, in three places: **World traffic** (quiet, normal, busy — the default —
or bustling scale peaceful launches ×0.5, ×1, ×2 and ×3), **Parties on the map at most** (a cap on every Living
World party; default 40, slider to 300, typeable to 5,000 — above 300 is experimental) and **Towns send
travellers to each other**. These change what the world does, not just what it draws; see *Settings at a glance*
for the full list.

### Can my caravan be attacked on the world map?

Yes — by war bands and raiding parties. A hostile war band or raiding party strong enough (strength 30 or more, with big threats
allowed by the storyteller) that steps onto the tile your caravan stands on fights you there, as a vanilla caravan
ambush; a raid stopped this way never reaches your colony. Bandit camps rob the passing merchants, settlers and
visitors on their own tile. With major threats on, a camp may ask your caravan for a [toll](guide/wars.md#bandit-camps)
one tile away. Pay, fight if you can, or turn back for free. Enough fighters can get you through for free too.

### What are the experimental settings?

**Robbery reports on followed towns** and **Dated road history rows** start off. Turn either on to see
what the towns have recorded. **Visitor recollections** starts on. Visitors, including Hospitality guests,
can thank you once for the latest help you gave their town in the last 30 days. The first colonist thanked
in conversation feels better and likes the visitor more for five days.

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
the next age. A faction's kind (its FactionDef) never changes: what the mod changes is the faction's *effective*
level, which raises its towns' production and its strength in battles and diplomacy. With *Danger from the world*
at *standard*, some raiders may also bring a weapon of the new age.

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
price factor, prosperity and strength in plain words. It also says what your name in a town, a free town, a war band,
a garrison, a blood feud and open matters are. The goodwill number on the diplomacy dialog, a hired band's
strength and the relations scale also carry short tooltips where they appear. This FAQ's *Territory, renown and
deeds* answers cover the same ground in more depth.

## Returning the war dead

### Can I avoid caravanning to return the dead?

Yes. For an open request, select the unburied, unforbidden body at your surface home. Enable *Notable people*,
*Return the war dead* and *Parties on the world map* in Living World's settings.

- **Ask kin to collect** requests a free pickup when you're at peace with the bereaved faction.
- **Hire courier** asks a visiting ground trader for a quote based on weight and distance. The trader must
  belong to a third faction at peace with both sides. Booking ends the visit. Keep silver available for loading.
  The fee is nonrefundable, and bandits can turn the trader back or take the body.

Leave the body in place until pickup. Track the party on the world map or in *Chronicle → Region*. Delivery
after the deadline earns no credit. Where goodwill or home-town fame applies, kin earn you 70% and a courier
40% of what you'd earn by bringing the body yourself.
