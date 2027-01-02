# Living World

![Steam Downloads](https://img.shields.io/steam/downloads/3846875441)
![Steam Subscriptions](https://img.shields.io/steam/subscriptions/3846875441)
![Steam Favorites](https://img.shields.io/steam/favorites/3846875441)

Your colony isn't the only story on the planet. A few settlers pitch their tents on empty land, and years later a city stands there. Another city loses a war, and all that's left is a ruin until somebody builds there again. Borders move. Rulers die, and their heirs remember who wronged the family.

Last summer you bought medicine from a nearby town. This winter its people may be at your gate asking for shelter. Your storyteller still sends raids. Sometimes you can see the raiders leave town and intercept them on the road.

**Dwarf Fortress** inspired this mod's living history, which unfolds even if you never leave your colony.

**[Subscribe on the Steam Workshop](https://go.urek.eu/lw)** or [install the ZIP from GitHub](#building-and-older-versions). For **RimWorld 1.7**, single player. Load [Harmony](https://steamcommunity.com/sharedfiles/filedetails/?id=2009463077) first. No DLC is required. Use only one world simulation per save.

> **Play on a copy of your save.** This mod is made with AI. One person decides what goes in and plays it. Most testing is automated. [How it was made and tested](docs/HOW-IT-WAS-MADE.md)

**[Your first year](docs/guide/first-year.md)** · [What does this letter want?](docs/FAQ.md#do-i-have-to-answer) · [Where are the raiders?](docs/FAQ.md#i-got-a-raid-warning-where-are-they) · [I want a quieter game](docs/FAQ.md#i-want-a-quieter-game) · [Other mods](#compatibility) · [Update or remove](#upgrading-or-removing-the-mod) · [Guide](docs/guide/README.md) · [FAQ](docs/FAQ.md) · [Modding](docs/modding-tuning.md)

![The world map: coloured land around each faction's towns, a ruin, and travellers on the road](docs/screenshots/workshop/01-world-map.png)

## Start here

**Adding the mod to an existing colony?** With Biotech, polluted land slowly recovers. To keep the pollution, turn off [The land recovers](docs/guide/settings.md#expansions) before loading. If the row names World Pollution Decay, that mod controls recovery. Existing colonies skip the welcome letter and the 30 years of history.

**New world?** By default you can watch 30 years of history unfold before you land. The welcome letter **Your world is running** opens the Chronicle.

**Once you're playing**, click the quill on the bottom bar to open the **Chronicle**. Check **Region → Open matters** for deadlines. Select a nearby town on the world map, open its **Town** tab and pin it to follow its news.

![Chronicle, Region: open matters at the top, then the towns and people you follow and the news from nearby](docs/screenshots/chronicle-region.png)

| If you want to… | Where to look |
|---|---|
| Sell your harvest | [Markets → Routes](docs/guide/trade.md#the-markets-page) estimates prices and travel time. |
| See who's coming | [Groups on the move](docs/guide/movement.md) shows who is on the road, and where they're going if you know it. |
| Make friends | [Factions](docs/guide/rulers.md#the-factions-page) shows rulers, goals and grudges. Send an envoy or host an heir. |
| Help a neighbour | [Break a siege](docs/guide/wars.md#sieges), [defend a town](docs/guide/wars.md#joining-the-defence) against mad animals or [back a rising](docs/guide/wars.md#back-a-rising). |
| Find someone | [People](docs/guide/history.md#people-from-a-town) lists the ones you've met. [Kidnapped colonists](docs/guide/wars.md#kidnapped-colonists) are under **Region → Open matters**. |
| Know what happened here | Select a town and open [Town → Story](docs/guide/history.md#towns-and-places-remember-you). |

[More pictures](docs/GALLERY.md)

<a name="whats-new-in-022"></a>
<a name="whats-new-in-021"></a>
<a name="what-came-with-020"></a>
<a name="what-came-with-019"></a>

## What's new in 0.22.1

[Small repairs](CHANGELOG.md#0221---2027-01-02) to 0.22, which brought the [**Why?** button](docs/guide/history.md#why), [picking a side in a war](docs/guide/wars.md#choosing-a-side-in-a-war) and released prisoners who walk home. [Everything that changed](CHANGELOG.md) · [What may come next](docs/ROADMAP.md)

## Settings

Open **Options → Mod options → Living World**. You can search, and **Glossary** explains the numbers. [All settings](docs/guide/settings.md) says what each one changes. For fewer letters, attacks or lines on the map, see [I want a quieter game](docs/FAQ.md#i-want-a-quieter-game).

<a name="collection-settings"></a>

To [bring home your war dead](docs/guide/trade.md#couriers-returning-the-war-dead), you need *Notable people*, *Return the war dead* and *Parties on the world map*.

### Upgrading or removing the mod

**Back up your save first.** An update keeps the history of your world. Read [what changes in an old save](docs/FAQ.md#are-my-old-saves-compatible-after-an-update) before you unpause.

**Going back to an older version?** Load the save from before the update. A save made in 0.22 or 0.22.1 isn't safe in 0.21.

**Removing the mod** takes three steps. If you skip them, you can lose people, bodies and silver that are on the road.

1. Bring everyone home from [defending a town](docs/guide/wars.md#joining-the-defence). If you remove the mod with that map open, the game can destroy the town and even its faction.
2. In **Options → Mod options → Living World**, press **Prepare this save for removing the mod**. Wait for **Living World is off**. If it stops, [keep the mod enabled](docs/FAQ.md#what-if-preparation-stops).
3. Save under a **new name**, then disable the mod.

Already disabled it? Enable it again and load your last save from before that.

## Reporting a problem

Press **Write a report** at the bottom of the settings and attach the file to an [issue on GitHub](https://go.urek.eu/lw-bug) or a comment on Steam. For lag, add the [performance log](docs/guide/settings.md#diagnostics). The mod sends nothing by itself.

## Compatibility

**[The full table](docs/COMPATIBILITY.md)** lists more mods, the versions we tried and any settings to change. [How Living World differs from other world mods](docs/FAQ.md#how-is-this-different-from-world-domination-20-rim-war-and-hegemony)

<!-- mods -->
| Mod | Does it work? | What to know |
|---|---|---|
| [Combat Extended](https://steamcommunity.com/sharedfiles/filedetails/?id=2890901044) | Works, with a note | We played the build for 1.6. Since 26 December there is one for 1.7, which we have not tried yet. |
| [Contact Tracing](https://steamcommunity.com/sharedfiles/filedetails/?id=3868576456) | Works, with a note | Our own small mod. Sick travellers can bring the plague, and Contact Tracing decides who catches it from them. |
| [Hospitality (Continued)](https://steamcommunity.com/sharedfiles/filedetails/?id=3509486825) | Works, with a note | Guests can come from real towns, and how you treat them is remembered there. If a [warning about a failed check](docs/COMPATIBILITY.md#more-about-some-of-them) comes up, tell us. |
| [Humanoid Alien Races](https://steamcommunity.com/sharedfiles/filedetails/?id=839005762) | Works | Better weapons and the people of towns keep to what each race may use and be. |
| [Rim War](https://steamcommunity.com/sharedfiles/filedetails/?id=2222935097) | Not together | A second world simulation. Its towns ignore our garrisons, and caravans cause errors in the save. We warn you. We played the continued version, which is gone from Steam. |
| [Vanilla Outposts Expanded](https://steamcommunity.com/sharedfiles/filedetails/?id=2688941031) | Works | New towns keep off an outpost and the tiles next to it. People in outposts don't count for the strength of your colony. |
| [Vehicle Framework](https://steamcommunity.com/sharedfiles/filedetails/?id=3014915404) | Works, with a note | Vehicles can trade on the road and break a siege. To build a road or explore a ruin, send a caravan on foot. |
| [World Domination 2.0](https://steamcommunity.com/sharedfiles/filedetails/?id=3680501610) | Not together | A second world simulation. It stops our war bands when they arrive and conquers towns its own way. We warn you. We read the older version, called Experimental. |
| [World Tech Level](https://steamcommunity.com/sharedfiles/filedetails/?id=3414187030) | Works | Its limit also holds for our towns: progress, gear, new factions, tribute, orders and commissions. |
<!-- /mods -->

If another mod replaces a raid, trader or visitor event, Living World says so at startup and in its settings. Your mod isn't listed, or something is wrong? [Tell us](https://go.urek.eu/lw-bug).

<a name="releases"></a>

## Building and older versions

**To install from GitHub,** download `LivingWorld-vX.Y.Z.zip` from [Releases](https://github.com/UrekD/LivingWorld/releases) and unpack it into `RimWorld/Mods/`. The mod's folder is the one with `About` and `Assemblies` in it. Older versions are there too. Don't enable it together with the Steam copy.

[Change simulation values with an XML patch](docs/modding-tuning.md) without rebuilding the mod.

**To build it,** you need a Windows install of RimWorld 1.7, .NET SDK 10, `make` and access to NuGet for `Lib.Harmony` 3.0.0-rc.3. The Makefile looks for the game's `Assembly-CSharp.dll` in the repository and its parent folders, and in a `RimWorld/` folder in any of them. Otherwise set `RIMWORLD_DIR=/path/to/RimWorld`.

| Target | What it does |
|---|---|
| `make build` | builds the mod into `Mods/LivingWorld/Assemblies/` |
| `make lint` | builds, then checks every XML def against the game's types without starting the game |
| `make link` | links `Mods/LivingWorld` into the game's `Mods/` folder |
| `make dist` | writes `dist/LivingWorld/` and `dist/LivingWorld.zip` |
| `make clean` | removes the build output |

Run `make test` for a ten-day game with automated checks. See `tools/autotest.sh` for how to set up the [ColonyScale](https://github.com/UrekD/ColonyScale) test tools.

## Sources and credits

Players whose feedback changed the mod. Thank you!

- **Chris_::;[NOR]** (Steam) asked whether animals, insects and mechanoids could attack other factions too, with a mark
  on the world map and a way to join the fight. Now they attack towns, and your caravan can help against animals (0.21).
- **DK 47423** (Steam) was warned of a war band of "100 something" and met three people. Letters and the world map now
  tell the strength of a band in words (0.19.1).
- **schraider** (Steam) asked for ways to wear a town down with waste or drugs, or to start a revolt. Pollution and hard
  drugs can now harm a town, and your silver can back a rising (0.11). schraider then asked for tainted food that
  brings shamblers or metalhorrors. Infected meals can now bring an outbreak, and the dead can walk in a silent town (0.17).
- **CordialVillain** (Steam) wanted to stop factions from advancing in technology, or to set them back. There is a setting for the
  one and a button for the other (0.1.0).

**Ideas** (no code was used):

- **Dwarf Fortress** by Bay 12 Games: a world with its own history that keeps going around the player.
- **[RimWar](https://github.com/TorannD/RimWar)** by TorannD, **[World Domination](https://steamcommunity.com/sharedfiles/filedetails/?id=3646291383)**, **Dynamic Diplomacy** and **More Faction Interaction**: earlier mods with wars and diplomacy on the world map. We read their descriptions and what players said about them.

**Used to build, run or test the mod:**

- **[RimWorld](https://rimworldgame.com/)** by Ludeon Studios. We read decompiled game code for reference, as the [EULA](https://rimworldgame.com/eula/) allows. None of it is in this repository.
- **[Harmony](https://github.com/pardeike/Harmony)** by Andreas Pardeike (MIT), at runtime from the [Harmony mod](https://github.com/pardeike/HarmonyRimWorld).
- **[ColonyScale](https://github.com/UrekD/ColonyScale)** (Unlicense) runs the test games, with [Wine](https://www.winehq.org/) (LGPL-2.1+) as built by [Kron4ek](https://github.com/Kron4ek/Wine-Builds), Xvfb (X.Org) and Mesa's lavapipe.
- **[ILSpy](https://github.com/icsharpcode/ILSpy)** (MIT) and Microsoft's **.NET SDK** (MIT).

**Other mods we built or read to work with them** (none of their code is here):

- **[Hospitality (Continued)](https://github.com/Zaljerem/Hospitality)** by Orion, continued by Zaljerem (GPL-3).
- **[Rimsential Spaceports (Continued)](https://github.com/Zaljerem/RimsentialSpaceportsContinued)** by Zaljerem (MIT). `tools/compat/` has our script that builds it for 1.7.
- **[Space Services](https://github.com/jdubarb/spaceservices)** by jdubarb (GPL-3.0). We only read it, to find out which mod "space visitors" meant.

## License

[PolyForm Noncommercial 1.0.0](LICENSE): free to use, change and share for any noncommercial purpose. Copies must keep the license and its `Required Notice` line, which credits UrekD. There is no warranty. The license covers the code in this repository, not RimWorld or the other projects above.

Living World is a community-made mod. It is not affiliated with or endorsed by Ludeon Studios. RimWorld is © Ludeon Studios.
