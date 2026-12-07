# Old settings files for the upgrade check

`vX.Y.Z.xml` is the settings file a player of release X.Y.Z would have (`tools/upgrade-check.sh` picks it by the old package's `modVersion` and writes it next to the old
save). RimWorld keeps only the values that differ from their default, plus the overlay mode (always saved), so a player who moved two sliders and switched one option off has
those keys. Only keys that release knows. A headless old release never writes the file itself (only the overlay buttons and the settings window do), so it is written here.
Every key in the file is compared with what the new build resolved; every key not in it must be the new build's default. Keep one bool turned off in each.
For a new release: copy the previous file, adjust it to that release's keys, and name it after the release.
