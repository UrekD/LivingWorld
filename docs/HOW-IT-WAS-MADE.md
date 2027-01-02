# How Living World was made and tested

**AI agents write the code and text for Living World.** One person directs them, decides what goes in and plays it. Nobody has read all of the code line by line. Living World is a work in progress, so use a copy of your save.

This page is about 0.22.1, released on 2 January 2027. It says what was tested, what went wrong and what nobody has tried yet.

## Who does what

**The maintainer** set out to build a world that carries on beyond your colony, in the spirit of Dwarf Fortress. They choose the features and their order, and settle questions about the rules of play. No release goes out without their word. They don't write the code by hand.

**AI agents** also research and design features, draw icons and run tests. The first version took about three days in October 2026. Since December, different agents have shared the work.

- One agent talks with the maintainer, hands out the tasks and decides what is merged.
- Others write one change each, with its tests and a report.
- An agent that didn't write the change reviews it. Large or risky changes, such as anything that touches your save, also go to an AI model from another company.
- Every picture of the mod's windows is looked at before a full release.

Agents read the game's code to learn how RimWorld works. None of that code is in this repository. They also studied Rim War, World Domination, Dynamic Diplomacy, Empire and other world mods, to see what players liked and what annoyed them. Living World doesn't use their code.

## Played by a person

The maintainer has played

- the first version, briefly
- a 0.19 test build, for 28 in-game days
- two 0.21 test builds, for 87 minutes in a running colony with other mods
- a 0.22 test build, for a short time.

That covers only part of the mod.

**A bug the tests missed.** While defending a town in a 0.22 test build, the maintainer let a colonist train on that town's dummy. The mod took it for an attack and cost the colony 51 goodwill. We fixed it before 0.22.0 came out.

## Tested by the computer

Most testing is automated. The real game starts, plays for some days at full speed, saves, loads and checks the world. Any error that isn't a known one from the game or another mod fails the test. The same starting seed must give the same history.

We ran the full suite on the last test build of **0.22.0**. The release differs from that build only in its version number.

| Test | Result |
|---|---|
| All test games | 188 of 191 passed on the first try. The other three passed on a second run. One exposed a bug we fixed in 0.22.1. A former colonist could end up defending a town unarmed. |
| With other mods | 21 of 22 sets of mods passed. In the last one, the test found no faction with a ruler and an heir. |
| Old saves | Saves of 0.21.0 and of an earlier 0.22 test build played on for 20 days without an error. |
| Removing the mod | The saves load and play on without it. |
| Pictures of the windows | 325 of 327 were taken and looked at. The opened filters of the **Legends** page are missing. |

For **0.22.1** we ran targeted checks. We skipped the full suite and the screenshot tour.

| Test | Result |
|---|---|
| The changed parts | 12 of 12 test games passed. |
| With Mercenaries For Me | Passed. |
| With Combat Extended | Inconclusive. The test stopped before we could check whether a copied rifle came loaded. |
| Old saves | Saves of 0.22.0 and 0.21.0 played on for 20 days without an error. |
| Removing the mod | The saves load and play on without it. |

[The table of mods](COMPATIBILITY.md) says which version was played with which mod.

## What nobody has tested

- **A long campaign played by hand.** Prices, the number of wars and visitors, and the danger from the world are tuned from automated games only.
- **Your mod list.** Many mods were tested in small groups, and some larger sets ran together. Nobody has played a long, heavily modded save by hand.
- **Adding or removing the mod by hand in a long-running save.** Only automated tests have covered those steps.
- **Multiplayer.** It isn't supported.

## Tried and dropped

- **An AI that picks and tells the news.** In two trials of 40 stories each, it got something wrong in 24 and 31 of them. Fixed rules picked the news just as well.
- **Cleverer raids.** After more than 5,000 test fights, the best new rule was only slightly better than the game's own. None was kept.

Something went wrong in your game? [Report it](https://go.urek.eu/lw-bug).
