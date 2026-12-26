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
