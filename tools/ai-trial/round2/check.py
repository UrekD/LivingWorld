"""Validate exactly the choices offered. No raw answer is ever displayed."""
import argparse
from collections import defaultdict
import json
from pathlib import Path
import sys

if not __package__:
    sys.path.insert(0, str(Path(__file__).resolve().parents[1]))

from check import normalized, unique_object
from round2.phrases import forms, length_ok, render
from round2.rules import pick, template_lines

HERE = Path(__file__).resolve().parent
LIMIT = 60


def situations(kind):
    return json.loads((HERE / "situations.json").read_text(encoding="utf-8"))[kind]


def validate(kind, case, raw):
    if not isinstance(raw, str):
        raise ValueError("invalid JSON")
    try:
        answer = json.loads(raw, object_pairs_hook=unique_object)
    except (ValueError, RecursionError):
        raise ValueError("invalid JSON") from None
    if kind == "B":
        if (not isinstance(answer, dict) or set(answer) != {"pick"}
                or answer["pick"] not in [o["id"] for o in case["options"]]):
            raise ValueError("illegal pick")
        return answer["pick"], set()

    if (not isinstance(answer, dict) or set(answer) != {"lines", "links"}
            or answer["links"] != [] or not isinstance(answer["lines"], list)
            or not 1 <= len(answer["lines"]) <= 3):
        raise ValueError("expected one to three lines and no links")
    facts = {f["id"]: f for f in case["facts"]}
    chosen = []
    for line in answer["lines"]:
        if (not isinstance(line, dict) or set(line) != {"fact", "form"}
                or not isinstance(line["fact"], str) or line["fact"] not in facts
                or not isinstance(line["form"], str) or line["form"] not in forms(facts[line["fact"]])):
            raise ValueError("unoffered fact or form")
        fact = facts[line["fact"]]
        if chosen and fact["order"] <= chosen[-1]["order"]:
            raise ValueError("duplicate or out of order")
        chosen.append(fact)
    if chosen[-1]["id"] != case["trigger"]:
        raise ValueError("missing trigger")
    if any(f["player"] for f in facts.values()) and not any(f["player"] for f in chosen):
        raise ValueError("missing colony event")
    evidence = {(f["date"], f["text"]) for f in chosen}
    text = render(answer["lines"], facts)
    sentences = {normalized(forms(f)[line["form"]]) for f, line in zip(chosen, answer["lines"])}
    if len(evidence) != len(chosen) or len(sentences) != len(chosen):
        raise ValueError("repeated sentence")
    if not length_ok(text):
        raise ValueError("length")
    return text, {(f["date"], f["text"]) for f in chosen[:-1]}


def opening(text):
    return normalized(text.partition(" · ")[2]).split()[:5]


def audit(kind, cases, rows):
    by_id = defaultdict(list)
    for row in rows:
        by_id[row["id"]].append(row)
    results, openings, previous = {}, [], set()
    for case in cases:
        key = case["id"]
        matches = by_id.pop(key, [])
        if kind == "A":
            plan = dict(lines=template_lines(case), links=[])
            control, fallback_context = validate(kind, case, json.dumps(plan))
        else:
            control, fallback_context = pick(case), set()
        error = None
        try:
            if len(matches) != 1:
                raise ValueError("duplicate answer" if matches else "missing answer")
            row = matches[0]
            if row.get("error") or row.get("attempts") != 1:
                raise ValueError("request failed")
            if type(row.get("seconds")) not in (float, int) or not 0 <= row["seconds"] <= LIMIT:
                raise ValueError("late or untimed")
            value, context = validate(kind, case, row.get("raw"))
            if kind == "A":
                if opening(value) in openings[-5:]:
                    raise ValueError("repeated opening")
                if previous & context:
                    raise ValueError("reused context")
        except ValueError as exc:
            value, error, context = control, str(exc), fallback_context
        if kind == "A":
            openings.append(opening(value))
            previous = context
        results[key] = dict(value=value, control=control, failure=error,
                            identical=not error and value == control)
    if by_id:
        raise ValueError("Unknown situation IDs")
    return results


def load(kind):
    cases = situations(kind)
    with (HERE / f"answers-{kind}.jsonl").open(encoding="utf-8") as src:
        rows = [json.loads(line, object_pairs_hook=unique_object) for line in src if line.strip()]
    return cases, audit(kind, cases, rows)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--set", choices="AB")
    args = parser.parse_args()
    for kind in args.set or "AB":
        cases, results = load(kind)
        for key, result in results.items():
            print(key, result["failure"] or ("identical" if result["identical"] else "valid"))
        failures = sum(bool(r["failure"]) for r in results.values())
        ties = sum(r["identical"] for r in results.values())
        print(f"{kind}: {len(cases)-failures} valid, {ties} identical ties, {failures} failures")
