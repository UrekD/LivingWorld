# Release checklist

`tools/release-checklist.py` goes through these points before a release. `tools/release.sh` calls it first and stops
until everything is done.

```
python3 tools/release-checklist.py 0.19.0                 # before the release
python3 tools/release-checklist.py 0.19.0 --rc            # while it is a candidate
python3 tools/release-checklist.py 0.1.2 --mod ContactTracing
```

- **OK**: nothing to do.
- **MISSING**: stops the release. The script names the file and the repair.
- **LOOK**: only a person can judge it. Look, repair or confirm it:
  `python3 tools/release-checklist.py 0.19.0 --confirm 4.description --who <you>`. When a file it speaks of changes,
  the point is open again.

Confirmations and proof are small files per version in `specs/release/` (Contact Tracing: `docs/release/`). Commit and
push them. With `--rc`, the date and the final version number do not count yet. The changes are counted from the last
release tag; `--since` names another one.

## 1 Changelog

`CHANGELOG.md` has a section for the version with the day of the release. Nothing in it is "planned" or "unreleased".
Every merge a player can notice has a line. People whose ideas we used are thanked.
When a player's public comment changed the mod, name them here, in the Steam news and in the README part
"Players whose feedback changed the mod" (name in bold).

## 2 About.xml

`modVersion` and `supportedVersions` are right. The description says that the mod is made by AI and to use a copy of the
save. Every sentence is still true.

## 3 Roadmap

`docs/ROADMAP.md` names this version and the next ones. Nothing that is in the changelog is still listed as coming.

## 4 Steam texts and news

`docs/workshop-<version>-news.md` exists and names the version. `docs/workshop-description.bbcode` has the AI notice and is
true. Both stay under 8,000 characters, without keys or placeholders. `tools/release.sh`
sends the first ```` ```bbcode ```` block of the news file as the Steam change note. Without that file it sends the changelog
section, which then has the same limit. `Mods/LivingWorld/News/UpdateNews.xml` has an entry for the version.

## 5 README, FAQ and guide

"What's new" in the README is about this version. `docs/guide/settings.md` explains every new setting. Days and
percentages agree with the tips in the game. Every link leads somewhere, also in the public repository.

## 6 How it was made

`docs/HOW-IT-WAS-MADE.md` says what was tested for this version and what was not.

## 7 Screenshots

Every picture in the README exists. One that is older than the last change of the screen it shows is looked at again.

## 8 Proof of the tests

Whoever runs a gate writes it down, with the commit it ran on:
`python3 tools/release-checklist.py 0.19.0 --prove removal --commit <commit> --who <you> --note "<last line of the run>"`.

The gates are the full set (`regression`), the saves of each version of the last release line (`upgrade-0.5.2` and so
on), `removal`, and the `tour` with every picture looked at. Contact Tracing has `autotest` and `tour`. If the mod
changes after a gate, apart from `About.xml`, the gate runs again.

## 9 Git

Everything is committed and pushed. No message credits an AI tool. No save of a player, private address or path is in
the changes.
