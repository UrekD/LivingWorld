# Old settings files for the upgrade check

`vX.Y.Z.xml` is the settings file a player of release X.Y.Z would have (`tools/upgrade-check.sh` picks it by the old package's `modVersion` and writes it next to the old
save). RimWorld keeps only the values that differ from their default, plus the overlay mode (always saved), so a player who moved two sliders and switched one option off has
those keys. Only keys that release knows. A headless old release never writes the file itself (only the overlay buttons and the settings window do), so it is written here.
Every key in the file is compared with what the new build resolved; every key not in it must be the new build's default. Keep one bool turned off in each.
For a new release: copy the previous file, adjust it to that release's keys, and name it after the release.

The v0.3.0 fixture spells out the new `banditCampFrequency` default (1×). A normal settings save omits it at 1×.
The v0.2.0 fixture covers loading with that key absent.

The v0.3.1 fixture has the same keys as v0.3.0 (v0.3.1 added no setting; only the developer range of `historyYears` grew to 550).

The v0.4.0 fixture adds the keys v0.4.0 introduced: `mapDetail` (always saved; 1 = Quiet, a player choice that must survive) and one of
the new report toggles switched on (`showRoadHistory`); `showRobberyReports` and `showVisitorRecalls` stay at their default (absent).

The v0.5.0 fixture adds the keys v0.5.0 introduced: `relationMarks`/`relationMarksLast` (always saved; 1 = Signs, a player choice),
a moved movement legend (`legendDX`/`legendDY`) and Frontier expeditions switched on; `boxDX`/`boxDY`/`legendW`/`legendH` stay default.

The v0.5.1 fixture has the same keys as v0.5.0 (v0.5.1 added no setting).
The v0.5.2 fixture has the same keys too (v0.5.2 added no setting).

The v0.19.0 fixture adds keys v0.19.0 introduced: `faithSpread` switched off and `historyTimeLapse` (always saved; 2 = Full).
`worldDanger` stays at its default (absent): as vanilla takes the renowned warlord's bonus away, and the check `bonus-boundary` of the plan expects it.
`historyYears` is 20, because 30 is the default since then; `banditCampFrequency` at 1× is omitted, as a normal save does.

The v0.20.0 fixture fits the settings class of 0.20.0-rc1 (there is no v0.20.0 yet). It has `historyTimeLapse` (always saved; 0 = Off, a player choice), `townPatients` switched off and
`showVisitorRecalls` switched off (its default became on). `worldDanger` is absent for the reason given for v0.19.0; `historyYears` 30 and `banditCampFrequency` 1 are defaults there, so they
are absent too. Without `frontierByDefault` the Frontier expeditions count as switched on by the player. Its package must be built from 0.20.0-rc1 (215996b3), or from the release 0.20.0 once it
exists, never from a branch with town threats: that one's saves have the clock already. The script reads a `-rcN` version as its release. When 0.20.0 ships with another setting, bring this file up to date.

The v0.21.0 fixture has the keys of v0.20.0 and `townThreatFrequency` at 2× (a player choice); `townThreats` stays at its default (absent), so attacks on towns go on in the new build.
