# Living World storyteller trial, round two

## Fixed opponents

Freeze these rules before reading any answers. Both sides see the same evidence.

**B.** Lead with news involving the colony or a faction that marched against or
raided it in the supplied recent events. Match saved faction IDs, never similar
names or a shared town. Within that group, then among the remaining reports,
rank conquest, razing and destruction together, then declaration of war,
rebellion, plague (more deaths first), peace, change of technological age,
famine, road, then other news. Break ties by date, today before older and
newer before older across quadrums and years, then by the first displayed
option (A through D). A matching pick is an automatic tie.

**A.** Use the trigger and up to two most recent earlier facts, reserving
one slot for the latest colony fact if needed. Put them in time order.
Use the plain dated wording throughout. An identical passage ties.
A rejected answer falls back to the fixed opponent and counts as a failure,
even if the reader likes the fallback.

Each part needs 27 wins in 40. Ties and failures earn no wins.

For the news rule, recapturing a town counts as conquest, joining or starting a
war counts as war, and a war ending in destruction counts as destruction.
The rule uses event types, the recorded plague count and whole game days.
Direct player events stay protected outside the replay menu. The colony
priority therefore applies to the colony's raiders in this sample.

## Run the frozen trial

Use Python 3.13 and the standard library. Run the tests from the repository root.

```bash
cd tools/ai-trial
python3 -m unittest -v
cd round2
```

Only `run.py` contacts a provider. The provider receives recorded game names,
phrases and events. Use the same trusted provider for both sets. Confirm the
configured model is Qwen4-35B-A3B-FP8. The provider defaults to its first model.
Use `--model ID` to select another configured ID. Each run replaces that set's
round-two answers. Keep the answers, checks, keys and votes private.

```bash
python3 run.py --provider l40 --set A
python3 run.py --provider l40 --set B
python3 check.py
python3 sheet.py --seed 1227
```

Use the round-one provider configuration in `~/.pi/agent/models.json`.
For a gateway without metrics add `--no-queue-check` only after independently
checking the queue is at most three. Otherwise the l40 preflight skips chat
when the queue is unknown or above three. For another endpoint replace
`--provider l40` with `--base "$base" --model "$model"` and supply
`AI_TRIAL_KEY` through the environment if needed.

Each case gets one fresh serial attempt, 4096 tokens at most, temperature
0.6 for A or 0.2 for B. Elapsed time includes the queue check. Anything
over 60 seconds fails. There is no retry or repair. The JSONL files keep
the raw content, token counts if available, timing and transport status.
`check.py` and `sheet.py` run the same validator in frozen order.

Give both readers only `sheet-A.md` and `sheet-B.md`. Keep `key-A.json`
and `key-B.json` separate. Ask readers to work independently and return
one line for every pair. Put each reader's two sets in one file.
Blank lines and headings starting with # are fine.

```text
A13 | read=Left | why=... | concerns=...
B17 | find=Right | why=... | concerns=...
A26 | read=Tie | why=... | concerns=...
```

Audit factual concerns before unblinding. From the same round2 directory run

```bash
python3 score.py judge1.txt judge2.txt
```

Check, sheet and score also accept `--set A` or `--set B`. The scorer rejects
malformed or duplicate votes and missing votes on undecided pairs. Identical
results always tie. Failures take precedence even when both sides display
the fallback. Wins, reader losses, ties and failures are separate counts.
The "both agree" row counts the intersection of each outcome and reports
disagreements separately. For the 27/40 bar every outcome except a win
counts against the model, including disagreement in the shared row.
A tie never reduces the denominator.

## What the choices mean

A uses one quadrum at a time. Each case offers the trigger and two to five
earlier events. Choose context from events involving the same factions and
the player's colony, preferring colony facts. If there are earlier colony
events, require a player trigger or a trigger connected to a colony event.
Offer colony facts first and include a chronological order field for same-day
events. The only accepted answer has the following shape.

```json
{"lines":[{"fact":"F1","form":"focus"},{"fact":"F3","form":"dated"}],"links":[]}
```

Use one to three distinct offered facts in increasing order, the trigger last
and at least one player event if offered. Each form is bound to the entire
event. The reviewer can inspect both wordings in `phrases.py`. Saved names
and places must match the complete typed event wording. Older chronicles
lack separate count fields, so only exact known formats with bound literal
slots qualify. Unknown forms and unsafe fields are skipped. The year appears
once. Evidence on the sheet retains the original event spelling, including
old game grammar errors. The model supplies no displayed text. These are
chronicle events and have no verified Legend restoration pairs. Only empty
links are legal. Never infer causes or a shared band.

Reject duplicate keys, extra fields, an invalid selection, a repeated
sentence, a passage outside 12–65 words or over 420 characters, a repeated
opening (first five words after the year among the last five notes) or
reuse of context from the preceding note. The dated template drops the
oldest optional fact if needed for length.

B accepts just `{"pick":"C"}` with an offered option ID. Both sides use
the same unedited news text. Each menu contains four different printed
reports within less than 15 days, with up to six earlier related facts.
Reserve space for a known matching raider when available. Exclude plunder,
fair previews and player reports. A new qualifying report supplies the
latest of four candidates. Archived issues can be combined. This replay
cannot establish that the reports originally tied in a live news queue.

## Reproduce the input offline

From the repository root in Bash, write a new scratch file. The collector
uses exclusive creation and never overwrites an existing sample.

```bash
cd tools/ai-trial
root=../../..  # the folder that holds the checkouts
sources=(
  "$root"/living-world/.work/golden-saves/{v0.4.0,v0.1.0}/*.rws
  "$root"/living-world/.work/savedata-gc2-traffic/Saves/LivingWorldAutotest.rws
  "$root"/living-world/.work/evidence-v061-soak-seeds/soak-*.log
  "$root"/lw-build15/.work/run/autotest-180d-life-lv-test-012457-{764129,764130}.log
  "$root"/lw-build07t/.work/run/autotest-20d-life-lv-test-010757-{1248268,1248269,1248270}.log
)
mkdir -p ../../.work/tmp
replay=$(mktemp -d ../../.work/tmp/trial2.XXXXXXXX)
python3 -m round2.freeze --seed 1227 --out "$replay/sample.json" "${sources[@]}"
cmp round2/situations.json "$replay/sample.json"
```

Keep these exact public test inputs. Never supply private saves or their
derivatives. The file lists SHA-256 digests of the 24 source files in
sorted path order. If temporary logs disappear the frozen file still works.

The sample excludes the union of round-one facts and options. Saved events
use the original absolute-tick calendar at longitude zero and must differ
in date or exact text. Logs lack absolute dates, so even undated text matches
are excluded there. Match chronicle text after landing to census entries by
event type and occurrence, requiring equal counts and checking event order.
Use the census day since landing. Match a queued item to a complete World
news bullet within five days. Discard incomplete or grouped matches.

Seed 1227 breaks ties when preferring unused evidence, then shuffles cases
and options. There were 82 distinct eligible triggers and 96 four-report
menus. Freeze 40 of each. Eighteen A cases include colony facts. Four B
menus come from saves and 36 from autotest logs. Only one B menu has a
verified raider match. Some cases share context or options within this
round. Treat them as reading comparisons, not independent samples of worlds.
This does not test live eligibility, visitors, production Legends, exact
game deadlines or effects on play.
