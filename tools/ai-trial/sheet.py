"""Prepare reader sheets and private answer keys."""
import argparse
import html
import json
from pathlib import Path
import random
import re

from check import load


def plain(value):
    # Keep data out of Markdown links, tables, headings and raw HTML.
    return re.sub(r"([\\*_`~\[\]#|>!+.-])", r"\\\1", html.escape(" ".join(value.split()), quote=False))


def dated(fact):
    return f"{plain(fact['date'])} — {plain(fact['text'])}"


def prepare(kind, cases, results, seed):
    sides = random.Random(f"{seed}/{kind}/side")
    draws = random.Random(f"{seed}/{kind}/draw")
    cases = cases.copy()
    sides.shuffle(cases)
    lines = ["# Colony chronicles" if kind == "A" else "# World news",
             "Mark Left, Right or Tie for each question. Judge each pair independently."]
    key = {}
    for case in cases:
        uid = case["id"]
        answer, issues = results[uid]
        entry = key[uid] = dict(flags=issues)
        left = sides.choice([True, False])
        if kind == "B":
            options = {o["id"]: o for o in case["options"]}
            draw = draws.choice(list(options))
            entry["draw"] = draw
        if not answer or any(issue.startswith("instruction") for issue in issues):
            entry["omitted"] = True
            continue
        entry["model_side"] = "Left" if left else "Right"
        when = case["season"] if kind == "A" else case["as_of"]
        lines.append(f"## {uid} · {plain(case['colony'])} · {plain(when)}")
        record = "\n".join("- " + dated(f) for f in case["facts"])
        if kind == "A":
            model = f"**{plain(answer['title'])}**\n\n{plain(answer['text'])}"
            control = record
            question = "Which would you rather read?"
        else:
            lines.extend(["### Recent events", record, "### Available news",
                          "\n".join("- " + dated(o) for o in options.values())])
            entry["pick"] = answer["pick"]
            model, control = ("The letter opens with this report. " + dated(options[k])
                              for k in (answer["pick"], draw))
            question = "Which would you rather find in your game?"
        for label, text in zip(("Left", "Right"), (model, control) if left else (control, model)):
            lines.extend(["### " + label, text])
        lines.extend([f"1. {question} ___", "2. Which is truer to the facts? ___", "3. Why, in one line? ___"])
    return "\n\n".join(lines) + "\n", key


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--set", choices="AB")
    parser.add_argument("--seed", type=int, default=1219)
    args = parser.parse_args()
    for kind in args.set or "AB":
        cases, _, results = load(kind)
        sheet, key = prepare(kind, cases, results, args.seed)
        Path(f"sheet-{kind}.md").write_text(sheet, encoding="utf-8")
        Path(f"key-{kind}.json").write_text(json.dumps(key, indent=2) + "\n", encoding="utf-8")
        omitted = sum("omitted" in k for k in key.values())
        print(f"{kind}: {len(key)-omitted} pairs, {omitted} omitted (see private key)")
