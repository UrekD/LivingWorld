# How Living World was made and tested

Living World is a **proof of concept and a work in progress**. AI coding agents wrote the first version over about
three days in October 2026 (16–18), directed by one person, and have gone on working on it the same way since. At
0.19.0 (29 December 2026) the repository's history holds more than 3,400 commits, made on 41 days. This page says who
did what, how it was checked, and what was not checked.

## Who did what

**The maintainer (human)** set the goal and the direction. The goal: a world beyond the colony that lives on its own,
in the spirit of Dwarf Fortress. Factions, towns, markets and people change over time, and the storyteller's raids,
caravans and visitors come from that world. The maintainer named the mods it should work with (Hospitality and the
"space visitors" mod, which turned out to be Rimsential Spaceports), chose what to build next, decided what to
publish, and supplied the game install. They did not write the code by hand. The code has not had a line-by-line
human review.

**AI agents** did the research, design, implementation, testing, reviews, icons and documentation:

| Role (first versions, to 0.5) | Work |
|---|---|
| Design and development | Design, implementation, bug fixes, test harness, test runs and documentation |
| Research | Other world-simulation mods, Hospitality, Spaceports and the 1.7 game API, using isolated Git worktrees |
| Independent reviews | The design and each batch of features |
| Icons | `tools/gen-art-v2.py` (v0.3.0 redraw, built on the helpers of `tools/gen-art.py`) draws bold-outlined greyscale PNGs that the game tints with the faction colour; `tools/gen-art-v3.py` drew the 41 command, menu and legend icons of v0.5.0 with the same renderer |

Since December 2026 the work is split differently, because one session that does everything loses track and lets
its own mistakes pass:

| Role (0.8 to 0.21) | Work |
|---|---|
| Coordinator | One session that talks with the maintainer, cuts the work into tasks, starts the runs, reads their reports and decides what is merged. Since 28 December it no longer writes code, reads long logs or does other long work itself |
| Writing runs | One task each, on a branch and in a checkout of its own. The run writes the code, its tests and a report |
| Reviewing runs | Another run than the one that wrote the change. It reads the change and names faults with file and line |
| Second look | A model of another maker reviews what is large or risky: candidates for a release, saved data, new systems |
| Small models | Open models on our own machines did small, clearly bounded work: text checks, analyses, simple tests |
| Picture runs | Look at every picture of a UI tour and list what is wrong |

The maintainer still chooses the features and their order, answers the questions on rules of play, and alone gives the
word for a release. Agents do not publish a release to the Workshop on their own.

**Machines.** At first the games ran without a screen on one shared Linux server. When that slowed other people's work, the
tests moved: for some days to servers with graphics cards, since 28 December to a second Windows PC that builds the mod
and plays test games side by side. Plans that need a real screen, and the picture tours, run on the maintainer's own PC
when they allow it.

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

   Those 21 reviews belong to the first version. Later each larger change got a review of its own, and after the repairs
   one confirming look. After three rounds the coordinator decides instead of asking for a fourth.
5. **Mistakes become checks (since 25 December).** A mistake that can come back gets a lint rule, a type that makes it
   impossible, or a test, not only a repair.
6. **One line of versions (since 26 December).** 0.8 to 0.19 were built one on top of the other and joined. Only the newest
   version that passed its checks is played, and the long release checks run on that one only. Before that, about
   21 hours of machine time went into release checks of builds that nobody was going to release.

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

**0.19 (state of 29 December 2026).** It contains everything since 0.5.2. A plan is one test game with
its own checks. The numbers come from the reports of the test runs, which are not in the repository.

| Check | Build | Result |
|---|---|---|
| Whole set of plans, all expansions | 0.19.0-rc2 | 91 of 93 passed: 56 of 58 in the main set, 35 of 35 variants. One of the others was a mistake in the test, one needed an unlocked screen; the second passed on the maintainer's PC with rc3 |
| Repeats after repairs to the tests, same mod code | 0.19.0-rc3 | 9 plans on the second PC and 8 of 8 on the maintainer's PC passed |
| Saves of 0.5.0, 0.5.1 and 0.5.2, and long-played saves | 0.19.0-rc2 | passed; of the 15 cases for 0.5.2, three only at the second try |
| Removal check | 0.19.0-rc2 | 10 of 10 saves load and play on without the mod |
| UI tour | 0.19.0-rc3 | 251 of 251 pictures taken and looked at, nothing that must be repaired before play |
| Far settling, 300 days on three seeds | the 0.17 line | passed: wars unchanged, near foundings down 20 % (limit 25 %) |
| Second look by another model | 0.19.0-rc1 | eight findings, all repaired in rc2 |
| Second look by another model | first build of rc4 | "do not merge": the goal of a ruler's successor was wrong. That change was taken back before rc4 was finished |
| Main set of plans | 0.19.0-rc4 | 57 of 58 passed; the plan of the courier failed there and passed on the maintainer's PC. |
| UI tour | 0.19.0-rc4 | 253 pictures taken and looked at. One check failed because it compared colour codes; that check and three things seen in the pictures are repaired in rc5 |
| Variants | 0.19.0-rc4 | 35 of 35 passed |
| Main set, variants and repeats | 0.19.0-rc5 | 58 of 58 and 39 of 39 passed on the maintainer's PC, on two builds before the last; 15 of 15 on the last one |
| UI tour | 0.19.0-rc5 | 253 of 253 pictures, all checks passed |
| Second look by another model | 0.19.0-rc5, then the build after it | "no" twice: five findings, then four. Five and two were repaired. The other two are small, were accepted for 0.19.0 and wait for 0.19.1 |
| Second look at those last repairs | 0.19.0 | "release: yes", one small remark for 0.19.1 |
| Main set of plans | 0.19.0 | 58 of 58 passed on the maintainer's PC |
| Variants | 0.19.0 | 40 of 40 passed on the maintainer's PC, one of them only at the second try, because its test mixed up two people of the same name |
| Saves of 0.5.0, 0.5.1 and 0.5.2, and six long-played saves | 0.19.0 | all loaded and played on for 15 or 20 days without an error |
| Removal check | 0.19.0 | the saves load and play on without the mod, no load error beyond those of a plain save |
| UI tour | 0.19.0 | 252 of 253 pictures taken and looked at; the last one is from the build before, which differs in a test only. Two checks failed; both look like faults of the tour, not of the mod, and wait for 0.19.1 |

**0.20 and 0.21 (state of 31 December 2026).** 0.20 was not released on its own: 0.21 contains it. The table is about the
candidates; its last rows are about the release build, which had the whole set, the old saves, the removal check and the tour
once more.

| Check | Build | Result |
|---|---|---|
| The storyteller's plans, a history with Cassandra, saves of 0.5.2 and 0.19.0 | 0.20.0-rc1 | 11 of 11 plans passed, the history is identical to that of 0.19.0, the old saves played on for 15 days with all expansions and with none |
| Removal check of a save under The Reeve | 0.20.0-rc1 | 8 of 8 |
| Plans of the attacks on towns, also with Combat Extended and with two Vanilla Expanded mods | 0.21.0-rc1 | all 21 passed |
| Second look by another model | 0.21.0-rc1 | four findings, all repaired in rc2 |
| Plans of the changed parts, removal check, a save of 0.19.0 | 0.21.0-rc2 | 17 of 17 plans and 18 of 18 removal cases passed, the old save played on |
| Second look by another model | 0.21.0-rc2 | four findings, all repaired in rc3 |
| Main set and variants, in blocks on the second PC | 0.21.0-rc3 | 105 of 107 plans passed. One needs drawn frames, which that PC does not make behind its lock screen. The other, about heirs who come as wards, depends on one town that lies elsewhere in the new history: 15 of its cases did not run, and the test has to be repaired |
| A save of 0.19.0, 20 days | 0.21.0-rc3 | passed |
| UI tour | 0.21.0-rc3 | 261 of 262 steps passed; the check of the last one was out of date |
| UI tour | 0.21.0-rc4 | 261 of 262 steps passed. The last one found a real fault: a merchant booked on the map's edge left at once |
| Second look by another model | 0.21.0-rc4 and that repair | four small faults, repaired in rc5, and one test that was too loose |
| Plans of the repaired parts | 0.21.0-rc5 | 4 of 4 passed; the three new cases failed on the build before the repairs, as they should |
| UI tour | 0.21.0-rc5 | 262 of 262 steps passed |
| Plans of the changed parts | 0.21.0-rc6 | 8 of 8 passed; the new cases failed on a build without the repairs, as they should |
| UI tour | 0.21.0-rc6 | 262 of 262 steps passed. The run before had 261: the last one hung on the random landing site, and the test was repaired |
| Second look by another model | 0.21.0-rc6 | four small gaps in "nobody under 18", repaired in rc7 |
| Plans of the repaired parts | 0.21.0-rc7 | 4 of 4 passed; the longer cases failed on a build without the repairs, as they should |
| Main set and variants | 0.21.0-rc7 | 105 of 107 passed on the maintainer's PC. The two others were mistakes in the tests; repaired, they passed 10 of 10 and 20 of 20 times |
| Plans of the repaired parts | 0.21.0-rc8 | 4 of 5 passed. In the fifth the test had left no animal standing; repaired, it passed with all expansions and with none |
| Play by hand | 0.21.0-rc7 and rc8 | the maintainer played 87 minutes in a running colony with other mods; no fault of this mod in the log |
| Main set and variants | 0.21.0 | 107 of 107 passed |
| Saves of 0.19.1 and 0.19.0, and six long-played saves | 0.21.0 | all loaded and played on for 15 or 20 days without an error, the saves of 0.19 with all expansions and with none |
| Removal check, also after helping a town and under The Reeve | 0.21.0 | the saves load and play on without the mod, no load error beyond those of a plain save |
| UI tour | 0.21.0 | 262 of 262 steps passed, every picture looked at |

**0.22 (state of 1 January 2027).** rc10 was the last candidate: the release is the same code and only the version in About.xml
differs.

| Check | Build | Result |
|---|---|---|
| Play by hand | 0.22.0-rc6 | the maintainer played it and found a fault the plans had missed: training on a town's dummy counted as an attack and cost 51 goodwill. Repaired in rc7 |
| Main set and variants, on the second PC | 0.22.0-rc7 | 120 of 122 passed. One met a fault of the game itself, fire past the edge of a map, and passed at the second try. One needs a PC that draws its window and has not run yet |
| Saves of 0.21.0 and 0.22.0-rc6, and one long-played save | 0.22.0-rc7 | all loaded and played on, those of 0.21.0 and rc6 for 20 days with all expansions and with none |
| Removal check | 0.22.0-rc7 | passed with all expansions and with none |
| Second look by another model | 0.22.0-rc7 | "no": the findings in the code were repaired in rc8 to rc10, those in the texts as well. Small ones were left for 0.22.1 |
| Main set and variants | 0.22.0-rc10 | 188 of 191 passed at the first try, the other three when played again. One met a fault of the game's own pathfinder. One had no guard to spare in its random caravan. One found a fault of this mod, repaired in 0.22.1: a former colonist could stand in a town's defence without a weapon when the one they should have got was bound to its owner |
| With other mods | 0.22.0-rc10 | 21 of 22 mod profiles passed. In the last one the test found no people with a ruler and an heir in its world |
| Saves of 0.21.0 and 0.22.0-rc9, and one long-played save | 0.22.0-rc10 | all loaded and played on for 20 days without an error, those of 0.21.0 and rc9 with all expansions and with none |
| Removal check, also after helping a town and under The Reeve | 0.22.0-rc10 | the saves load and play on without the mod, no load error beyond those of a plain save |
| UI tour | 0.22.0-rc10 | 325 of 327 steps have a picture, 25 of them only after a repair of the tour's own code. The AI that built this candidate looked at every one. The two without a picture, the opened filters of the Legends page, fail because the tour closes the window before them. One long ruler's goal is cut off on the Factions page, as in 0.21; its tooltip shows it whole |

**0.22.1 (2 January 2027).** A patch gets the plans of what it changed. The full set and the UI tour were not repeated: those of
0.22.0 above stand.

| Check | Build | Result |
|---|---|---|
| The plans of what changed | 0.22.1 | 12 of 12 passed. The new cases for a capture at peace and an empty treasury failed on the build before their repair, as they should |
| With Mercenaries For Me | 0.22.1 | the compatibility plan passed |
| With Combat Extended | 0.22.1 | not shown: without a graphics card that mod stops the test before it reaches the changed case, a copied rifle that comes loaded |
| Saves of 0.22.0 and 0.21.0 | 0.22.1 | both loaded and played on for 20 days with all expansions without an error |
| Removal check, also after helping a town and under The Reeve | 0.22.1 | the saves load and play on without the mod, no load error beyond those of a plain save |
| Second look by another model | the build before 0.22.1 | "yes" after two repairs: a capture at peace, and the notices of a road nobody could pay for. Both are in 0.22.1 |

**Tried and dropped.** Not everything that was built is in the mod:

- An AI model that picks and tells the storyteller's news: two trials of 40 situations each, judged without knowing the
  author. Free texts said something false in 24 and 31 of 40 cases, and a fixed rule picked the news as well.
- Hand-written rules for cleverer raids: 980 test fights, then 4,200 on other seeds. The best rule gained 2.6 points where
  5 were asked for, so none was kept.

**UI tour** (`tools/uitour.sh`): a windowed run under Xvfb with software Vulkan that opens every Chronicle page,
plus featured dialogs, letters and inspect tabs. The tours of 0.19 ran on the maintainer's PC instead, those of 0.21 and 0.22 on the second PC. They supply the
README screenshots; seven of those are still from the tours of 0.19 and 0.21.

## What has not been tested

- **Real play.** The maintainer played the first version briefly ("seemed workable") and some in-game weeks of later
  releases. The maintainer played the fifth candidate of 0.19 for 28 in-game days, the last two of 0.21 for 87 minutes and the sixth of 0.22 for a short time,
  not every part of them. Apart from that it has only run in the automated harness. Balance (prices, war frequency, how often visitors come, how much danger
  comes from the world) is tuned from automated runs only.
- **Large mod lists.** Pinned mod sets have been exercised together in the harness. Manual interactions and play
  on a real modded save remain open. [Compatibility results](compat-hospitality-spaceports.md)
- **Old saves.** Adding the mod to a running save and the *Prepare this save for removing the mod* switch are covered
  by code and the autotest, not by a save that somebody played by hand.
- **Multiplayer.** Not considered.

Use it on a copy of your save. Most parts have a switch of their own in the mod settings; rulers and basic prisoner
tracking have none.
