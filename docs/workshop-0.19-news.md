# Living World 0.19

## Change note

```bbcode
[h2]Living World 0.19: everything new since 0.5.2[/h2]
This is the first update since 0.5.2. It brings all the work of versions 0.6 to 0.19 at once. You can keep playing your 0.5.2 save, and your world keeps its past. [b]Make a copy of the save first[/b], and keep that copy in case you want to go back.

[h2]Before you play on[/h2]
[list]
[*]Load your save and look through the mod settings once. Inside the game, only players with HugsLib see news of this update. These start on, also in a running save: [b]Sickness in towns[/b], [b]Drugs sold to a town can hook it[/b], [b]Anomaly in towns[/b] (with Anomaly), [b]Your ideoligion spreads[/b] (with Ideology) and [b]Visitor recollections[/b]. Each has its own switch.
[*][b]Frontier expeditions[/b] starts off in a running save, unless you had it on there in 0.5. Turn it on inside the loaded game if you want far settling there. At the main menu you set it for new worlds.
[*]Want a calmer world? Set [b]Danger from the world[/b] to [b]as vanilla[/b]. That stops tribute demands and the extra raids for revenge or hostages. The storyteller can still send raids.
[*]The switch for bandit camps is gone. Set [b]Bandit camp frequency[/b] to 0× instead. If you had switched the camps off, it starts at 0×. Caravans already on the move can pass existing camps free on that journey.
[*]With [b]Dynamic market prices[/b] on, towns use up the goods you sell them. You cannot buy those back.
[*]The 30 years of history in a new world take longer to generate than the old 2. If you had changed [b]History before landing[/b] yourself, your number stays.
[*]With Contagion or Contact Tracing, that mod decides how plague spreads in your colony. With the Hospital mod, sick towns can send you patients. [b]Patients from sick towns[/b] turns that off. With Vehicle Framework, send a caravan without vehicles to explore a ruin.
[/list]

[h2]What is new[/h2]
[list]
[*][b]Worlds with a past.[/b] New worlds start with 30 years of history (0.5 had 2). You can watch it on the map while you choose where to land.
[*][b]Ruins and town stories.[/b] Send a caravan to explore the ruin of a fallen town, once per ruin. Open [b]Story[/b] on a town's tab to read what happened there.
[*][b]People who come to you.[/b] Survivors of a fallen town may ask for shelter, mourners may visit a grave, and a friendly ruling house may ask you to host its heir for a season.
[*][b]Kidnapped colonists.[/b] When raiders from one of the world's towns take a colonist, you learn where they are held. Pay the ransom within 42 days, make peace, or defeat the town's defenders and bring them home.
[*][b]Bandit tolls.[/b] With major threats on, a camp can stop your caravan and ask for a toll. Pay, fight or stop. Bring enough fighters and you pass free.
[*][b]Sickness and drugs.[/b] A town with plague shuts its gates, and your food and medicine can save lives. If too many die, the town can fall silent. Travellers can bring plague to your door, and you can turn them away. Hard drugs you sell can start an epidemic.
[*][b]War.[/b] Small raids have their own look on the map. You can pay an occupied town's founders to back a rising. Wars can earn names, and quiet wars can end.
[*][b]Trade.[/b] Agree on a price with a merchant you know before you make the goods. While packing a caravan, see what sells well at your destination.
[*][b]Far settling (Frontier expeditions).[/b] Scouts and settler columns can found towns 30 to 80 tiles from home.
[*][b]With Anomaly:[/b] meals from your kitchen can carry an infection to a town. The trade window gives no warning.
[*][b]With Ideology:[/b] people who follow your ideoligion and go home win some of their town over to it. Rulers of another faith may forbid it.
[*][b]Clearer screens.[/b] The Chronicle opens on the Region page, long lists fold away, and the mod settings have a glossary. [b]Write a report[/b] in the mod settings saves a text file about a problem and opens its folder. Nothing is sent: attach it to a [url=https://github.com/UrekD/LivingWorld/issues]GitHub issue[/url].
[/list]

[h2]New in 0.19: neighbours come first[/h2]
With [b]Parties on the world map[/b] on, a faction with a friendly town near you is usually a little likelier to be picked when your storyteller sends visitors or a trade caravan. Distant factions are never shut out, and the change is gentle.
[list]
[*]A near town is one within 20 tiles of your colony, or up to 40 where towns are sparse. A trade pact and a good name there help. One friendly neighbour against one distant faction sends the party about 59% of the time instead of 50%, or about 68% with a pact and some fame. No faction drops below half or rises above one and a half times its old chance.
[*]Turn [b]Parties on the world map[/b] off and the odds are as before. Hospitality still chooses its own guests. Requested traders, invitations and deals keep their town. Raids do not change.
[/list]

[h2]Removing Living World[/h2]
Never just switch the mod off in a running save, or you lose people, bodies and silver travelling with its groups. In the mod settings, press [i]Prepare this save for removing the mod[/i], wait for the “Living World is off” message, save under a new name, then switch the mod off.

All changes, version by version: [url=https://github.com/UrekD/LivingWorld/blob/main/CHANGELOG.md]changelog[/url].
```

## Description

### Mods/LivingWorld/About/About.xml

| Old | New |
| --- | --- |
| - Raids, caravans and visitors travel the world map from real towns, and bring their news with them. | - Raids, caravans and visitors can travel the world map from real towns, and bring their news with them. |

### docs/workshop-description.bbcode

Already updated in this release.

| Old | New |
| --- | --- |
| [*]Raids, caravans and visitors travel from real towns and bring their news with them. | [*]Raids, caravans and visitors can travel from real towns and bring their news with them. |
| Every subsystem can be switched off in the mod settings. | Most parts have a switch of their own in the mod settings, among them the economy, diplomacy, wars, sickness, faiths, notable people and parties on the world map. You can also turn down [i]Danger from the world[/i] and [i]Bandit camp frequency[/i]. Rulers and basic prisoner tracking have no switch. |

### docs/guide/trade.md

Already updated with the "Neighbours come first" section; no change needed.

## Pictures

No new pictures.