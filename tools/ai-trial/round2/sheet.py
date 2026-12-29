"""Write blind pairs and private keys for the second trial."""
import argparse
import json
from pathlib import Path
import random
import sys

if not __package__:
    sys.path.insert(0, str(Path(__file__).resolve().parents[1]))

from sheet import dated, plain
from round2.check import HERE, load
from round2.freeze import SEED


def prepare(kind, cases, results, seed):
    rng = random.Random(f"{seed}/round2/{kind}")
    cases = cases.copy()
    rng.shuffle(cases)
    if kind == "A":
        title = "Colony chronicles"
        question = ("Which would you rather read in the game? Consider clarity, how memorable "
                    "the passage is and whether it stays true to the events. The last event "
                    "is the occasion for the passage.")
        field = "read"
    else:
        title = "World news"
        question = ("Which report would you rather find leading the next letter? Consider "
                    "importance, freshness and continuity with recent events.")
        field = "find"
    lines = ["# " + title, question, "Choose Left, Right or Tie independently for each pair. "
             "Rate identical passages Tie. Give one line per pair, including a brief reason "
             "and any factual concern."]
    key = {}
    for case in cases:
        uid = case["id"]
        result = results[uid]
        entry = key[uid] = dict(model_side=rng.choice(["Left", "Right"]),
                                failure=result["failure"], identical=result["identical"])
        when = case["season"] if kind == "A" else case["as_of"]
        lines.append(f"## {uid} · {plain(case['colony'])} · {plain(when)}")
        if kind == "A":
            facts = sorted(case["facts"], key=lambda f: f["order"])
            lines.append("### Events")
            pair = [plain(result[k]) for k in ("value", "control")]
        else:
            facts = case["facts"]
            lines.append("### Recent events")
            options = {o["id"]: o for o in case["options"]}
            entry.update(pick=result["value"] if not result["failure"] else None,
                         rule=result["control"])
            pair = [dated(options[result[k]]) for k in ("value", "control")]
        lines.append("\n".join("- " + dated(f) for f in facts))
        if kind == "B":
            lines.extend(["### Available news", "\n".join("- " + dated(o) for o in options.values())])
        if entry["model_side"] == "Right":
            pair.reverse()
        lines.extend(["### Left", pair[0], "### Right", pair[1],
                      f"`{uid} | {field}=Left/Right/Tie | why=... | concerns=...`"])
    return "\n\n".join(lines) + "\n", key


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--set", choices="AB")
    parser.add_argument("--seed", type=int, default=SEED)
    args = parser.parse_args()
    for kind in args.set or "AB":
        cases, results = load(kind)
        sheet, key = prepare(kind, cases, results, args.seed)
        (HERE / f"sheet-{kind}.md").write_text(sheet, encoding="utf-8")
        (HERE / f"key-{kind}.json").write_text(json.dumps(key, indent=2) + "\n", encoding="utf-8")
        print(f"{kind}: {len(key)} pairs, {sum(k['identical'] for k in key.values())} identical ties, "
              f"{sum(bool(k['failure']) for k in key.values())} failures")
