# How Living World was made and tested

Living World is a **proof of concept and a work in progress**. AI coding agents wrote the first version over about
three days in October 2026 (16–18), directed by one person, and have gone on working on it the same way since. By
the texts for 0.8 (26 December 2026) the repository's history holds about 2,570 commits, made on 38 days. This
page says who did what, how it was checked, and what was not checked.

## Who did what

**The maintainer (human)** set the goal and the direction. The goal: a world beyond the colony that lives on its own,
in the spirit of Dwarf Fortress. Factions, towns, markets and people change over time, and the storyteller's raids,
caravans and visitors come from that world. The maintainer named the mods it should work with (Hospitality and the
"space visitors" mod, which turned out to be Rimsential Spaceports), chose what to build next, decided what to
publish, and supplied the game install. They did not write the code by hand. The code has not had a line-by-line
human review.

**AI agents** did the research, design, implementation, testing, reviews, icons and documentation:

| Role | Work |
|---|---|
| Design and development | Design, implementation, bug fixes, test harness, test runs and documentation |
| Research | Other world-simulation mods, Hospitality, Spaceports and the 1.7 game API, using isolated Git worktrees |
| Independent reviews | The design and each batch of features |
| Icons | `tools/gen-art-v2.py` (v0.3.0 redraw, built on the helpers of `tools/gen-art.py`) draws bold-outlined greyscale PNGs that the game tints with the faction colour; `tools/gen-art-v3.py` drew the 41 command, menu and legend icons of v0.5.0 with the same renderer |

The game's code was decompiled locally with ILSpy so the agents could read vanilla methods. The decompiled code was
used only as reference and is not in this repository.

## Process

1. **Research.** Agents surveyed existing mods that simulate the world (RimWar, World Domination, Dynamic Diplomacy,
   Empire and others) for what players liked and complained about. They read the source of Hospitality (Continued),
   Rimsential Spaceports (Continued) and Space Services to plan the integrations, and wrote a reference of the 1.7
   game API.
2. **Design.** A design document went to both reviewers before any code was written. Their amendments covered save
   keys and IDs, using vanilla goodwill as the single source of truth for war and peace, the incident worker swap
   protocol, applying the price factor exactly once, and keeping strong factions from snowballing. All were
   adopted.
3. **Milestones.** The world simulation came first: settlement economy, faction states, wars, expansion and history
   before landing. Then world parties on the map and the bridge from storyteller incidents to them, markets,
   recurring figures, the integrations, and the colony-facing features (diplomacy, demands, prisoners, feuds,
   careers, legends).
4. **Review and fix rounds.** After each batch of features, a reviewer read the change and reported defects. There
   were 21 reviews, including the design reviews. Findings included
   - a succession split that changed the faction list while it was being iterated;
   - a peace gift that was credited twice;
   - a retiring figure whose heir could be pruned at the figure cap;
   - a colony whose only colonists were away on a mercenary contract counting as lost.

   Every finding was fixed or explicitly declined with a reason, and most fixes got a regression check in the
   autotest.

## How it was tested

**Offline def check** (`make lint`, no game process). It loads the real `Assembly-CSharp.dll` and checks every XML
def field and cross-reference of the mod against the game's types.

**In-game autotests** (`tools/autotest.sh`, `make test`). The real game runs headless: the Windows 1.7.4980 build under
Wine, or the native Linux 1.7.4979 build, both offline, with all expansions unless a plan says otherwise. Each run
starts a quick game on a fixed seed, runs the given in-game days at full speed, saves and reloads halfway, and checks
invariants. It fails on any error in the log that isn't a known vanilla or third-party one. For the 51 plans run
for the 2026-11-22 publication, see `tools/regression.sh` at commit `bf30eb5`. They included feature groups with
forced events, some repeated with fewer or no expansions (normal, history, faiths, townmaps, xenotypes, news
and agency), integration plans with Hospitality, Spaceports and Vanilla Outposts Expanded, a compatibility block on save folders with
other popular mods (Geological Landforms, Vanilla Expanded Framework with VE Base Generation and VFE Medieval 2, Classical
and Settlers, Vehicle Framework with Vanilla Vehicles Expanded, Humanoid Alien Races with two Vanilla Races Expanded
races, and one folder with all of them plus more VFE factions, Vanilla Trading and Events Expanded, Smarter Visitors,
World Tech Level and Roads of the Rim), then a removal check that loads saves in a game without the mod. All 51
passed with 0 errors. Four of them (town maps and agency on the heavily modded folders) failed on
the first pass while the test machine was overloaded by other work: two stalled long enough to trip the watchdog, one
missed a ruler's letter, and one logged an error from VE Base Generation's own road generation. All four passed when
rerun on their own. History is deterministic per seed: a 10-year generated history is compared line by line against a
recorded golden, and features that are off must reproduce it exactly.

Release gate for v0.3.1 (2026-12-14): all 60 regression plans passed with 0 errors, the 10-year history matched its
golden with and without expansions and was identical across two runs, the removal check passed on all 10 saves (on
the second run; the first hit a one-frame engine error while reloading, outside the mod's code), and saves made by
v0.2.0 and v0.3.0 (with and without expansions, plus long-played saves of 65 to 220 days) loaded and played on. Generated
histories of 100, 300 and 500 years on three seeds stayed within the ranges of v0.3.0 (wars, battles, captures,
rebellions, defeated factions, towns), at 0.5 to 1.1 times its time per year and about the same peak memory. The
developer-only 550-year history stayed in the same ranges and under 5 GB, but took 11 to 25 minutes to generate while
three other games ran on the machine.

Longer runs:

- **life:** 30 days on Peaceful, nothing forced. It shows what happens on its own.
- **soak:** a 30-day run.
- **stress:** a full planet of about 920 towns and 314,000 people after 5 history years. The mod took about 1.2 s of
  the 25 s of tick time per in-game day.

All three passed with 0 errors when first published (2026-10-20). They were not rerun for later updates.

Since v0.3.1 (versions and dates are in the [changelog](../CHANGELOG.md): 0.4.0 on 2026-12-19, 0.5.0 to 0.5.2 on
2026-12-20 to 22, then 0.8):

- **Old saves.** `tools/upgrade-check.sh` loads a save that an earlier release made, and long-played saves, and
  plays on in the new build.
- **Feature checks for v0.4.0.** Its new readers came with their own case plans, and the map detail choices were
  checked to change the display only.
- **The same seed, the same history (0.8).** Two worlds from one seed must end with the same chronicle and the same
  world, also on the real new-game pages after going back and generating again (plans `history-twice` and
  `history-prelanding`).
- **Text lint (0.8).** `tools/lint-mod.py` reads the mod's source and texts for mistakes that happened once
  before, without a build or a game.

This page has no release-gate numbers for versions after v0.3.1.

**UI tour** (`tools/uitour.sh`): a windowed run under Xvfb with software Vulkan that opens every Chronicle page,
plus featured dialogs, letters and inspect tabs. It supplies most README screenshots. The anniversary recap
comes from a 61-day simulation save opened in the game.

## What has not been tested

- **Real play.** Apart from one short play test by the maintainer ("seemed workable"), it has only run in the
  automated harness. It has not been played on a real long-running save. Balance (prices, war frequency, how often
  visitors come) is tuned from automated runs only.
- **Large mod lists.** Pinned mod sets have been exercised together in the harness. Manual interactions and play
  on a real modded save remain open. [Compatibility results](compat-hospitality-spaceports.md)
- **Old saves.** Adding the mod to a running save and the *Prepare this save for removing the mod* switch are covered
  by code and the autotest, not by a real save.
- **Multiplayer.** Not considered.

Use it on a copy of your save. Every subsystem can be switched off in the mod settings.
