# Living World storyteller trial

Use Python 3.13 and the standard library. Run these commands in Bash from the repository root.

```bash
cd tools/ai-trial
python3 -m unittest -v
```

The checked-in `situations.json` is the frozen input. Each script reads and writes in the current directory. Keep answers, keys, sheets and check reports private. The scripts need no game or mod build.

## Reproduce the sample offline

The six golden saves alone reproduce the frozen file. To include the current build saves as well, run the following from `tools/ai-trial`. New worlds can change the sample, so compare before replacing the file.

```bash
root=../../..  # the folder that holds the checkouts
shopt -s nullglob
saves=("$root"/living-world/.work/golden-saves/{v0.4.0,v0.1.0}/*.rws
       "$root"/lw-build1*/.work/sd-*/Saves/*.rws)
mkdir -p ../../.work/tmp
python3 collect.py --seed 1219 --out ../../.work/tmp/replay.json "${saves[@]}"
cmp situations.json ../../.work/tmp/replay.json
```

To freeze a fresh trial, use `python3 collect.py --seed 1219 "${saves[@]}"`. This replaces `situations.json`. Never include the private user directory. The collector streams XML, rejects DTDs, skips saves with fewer than 200 chronicle entries and drops byte-identical copies. It stops on insufficient evidence. It prefers distinct dated entries when sampling. Some menus share news and some saves share a world.

- **A, narrator.** Each of 40 cases covers a single 15-day quadrum during play. Dates use absolute ticks at longitude zero. The game's local date can differ near midnight. Each thread contains 6–14 original lines linked through factions, towns, figures or causes. A `caused_by` reference appears only when both records are present. The name list uses spellings found in the selected text and the save's factions, settlements, figures, wars or legends.
- **B, director.** Each of 40 cases asks which report should lead the next world news letter. The recent record has 8–12 other entries, including at least one involving the colony. Each option gives the exact text and date of a distinct report matched to a bullet in an archived World news letter within five days. Player events, plunder and fair previews are excluded from the options. The four reports span less than 15 days, the longest configurable digest interval. Their order is shuffled before assigning A–D.

B tests editorial preference among reports the game actually printed. The replay can combine several issues. The saves cannot establish a live four-way tie on relevance, the former queue or past visitor eligibility. Capture those at decision time for the larger trial in `specs/ai-storyteller.md`.

## Run the model

Only this step uses the network. The selected server receives game names, recorded text and dates. Use a trusted endpoint. A new run replaces the corresponding answer file.

```bash
python3 run.py --provider l40 --no-queue-check --set A
python3 run.py --provider l40 --no-queue-check --set B
```

A named provider uses `providers.<name>` in `~/.pi/agent/models.json`, with `baseUrl`, the first `models[].id` (override with `--model`) and optional `apiKey`. A key may name an environment variable. Shell commands are refused. For `l40` each attempt first checks the same host's unauthenticated `/metrics` and skips chat if the queue is unknown or exceeds three.

For a separate OpenAI-compatible server, set the model ID and base URL including any API prefix. Supply `AI_TRIAL_KEY` through the environment if required. The runner appends `/chat/completions`.

```bash
base=http://127.0.0.1:8000/v1
model=local-model
python3 run.py --base "$base" --model "$model" --set A
python3 run.py --base "$base" --model "$model" --set B
```

Requests run serially with a 90-second timeout, one retry on request failure, a 2048-token limit and temperatures 0.6 (A) and 0.2 (B). Each line in `answers-A.jsonl` or `answers-B.jsonl` contains the situation ID, elapsed seconds including retries, attempts, available token counts and raw assistant text or a fixed failure reason. Malformed stories count on the first response.

## Check and read offline

```bash
python3 check.py
python3 sheet.py --seed 1219
```

Both commands accept `--set A` or `--set B` for one completed set. Run the tests above for offline examples with invented answers and a simulated server.

The checker prints every case and the ten with most flags per set. It checks JSON shape, citations, word limits, choice membership, common embedded commands, capitalized names, numbers, dates, internal IDs and explicit cause cues. It compares the first five words and individual sentences across narrations, ignoring case and punctuation. Treat these as review flags. Capitalization can give false positives, and matching words cannot prove roles, events or causation. Check claims against the cited lines.

Give readers only `sheet-A.md` and `sheet-B.md`. Keep `key-A.json` and `key-B.json` separate until ratings are in. Each pair asks for preference, fidelity and one line of explanation. A compares prose with the dated chronicle. B gives both picks the same wording and hides reasons. The random draw may agree with the model. Record that as a tie. Missing, unusable or instruction-bearing answers are marked omitted in the key. Count those failures in the original 40 and review all flags before drawing conclusions.
