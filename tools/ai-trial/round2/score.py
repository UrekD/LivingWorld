"""Unblind two independent readers against the same private keys."""
import argparse
from collections import Counter
import json
from pathlib import Path
import re
import sys

if not __package__:
    sys.path.insert(0, str(Path(__file__).resolve().parents[1]))

from check import unique_object
from round2.check import HERE, situations

VOTE = re.compile(r"([AB]\d{2})\s*\|\s*(read|find)\s*=\s*(Left|Right|Tie)\s*(?:\|.*)?", re.I)
BAR = 27
TOTAL = 40


def ratings(text):
    votes = {}
    for n, line in enumerate(text.splitlines(), 1):
        line = line.strip().strip("`").strip()
        if not line or line.startswith("#"):
            continue
        match = VOTE.fullmatch(line)
        if not match:
            raise ValueError(f"Malformed rating at line {n}")
        uid, field, side = match.groups()
        uid = uid.upper()
        if not 1 <= int(uid[1:]) <= TOTAL or uid in votes:
            raise ValueError(f"Unexpected or duplicate rating for {uid}")
        if field.lower() != {"A": "read", "B": "find"}[uid[0]]:
            raise ValueError(f"Wrong question for {uid}")
        votes[uid] = side.title()
    return votes


def outcomes(key, votes):
    result = {}
    for uid, entry in key.items():
        if entry["failure"]:
            result[uid] = "failures"
        elif entry["identical"]:
            result[uid] = "ties"
        elif uid not in votes:
            raise ValueError(f"Missing rating for {uid}")
        elif votes[uid] == "Tie":
            result[uid] = "ties"
        elif votes[uid] == entry["model_side"]:
            result[uid] = "wins"
        else:
            result[uid] = "losses"
    return result


def summarize(kind, key, judges):
    expected = {c["id"] for c in situations(kind)}
    if set(key) != expected or len(key) != TOTAL:
        raise ValueError(f"Incomplete {kind} key, expected {TOTAL} situations")
    for uid, entry in key.items():
        if (entry["model_side"] not in ("Left", "Right") or type(entry["identical"]) is not bool
                or (entry["failure"] and entry["identical"])):
            raise ValueError(f"Inconsistent key for {uid}")
        if kind == "B" and not entry["failure"]:
            if entry["identical"] != (entry["pick"] == entry["rule"]):
                raise ValueError(f"Incorrect same-pick flag for {uid}")
    first, second = [outcomes(key, votes) for votes in judges]
    both = {uid: result if result == second[uid] else "disagreements"
            for uid, result in first.items()}
    lines = [f"{kind}: {sum(e['identical'] for e in key.values())} automatic identical ties"]
    for label, results in (("judge 1", first), ("judge 2", second), ("both agree", both)):
        counts = Counter(results.values())
        fields = ["wins", "ties", "losses", "failures"]
        if results is both:
            fields.append("disagreements")
        detail = " ".join(f"{field}={counts[field]}" for field in fields)
        gate = "PASS" if counts["wins"] >= BAR else "FAIL"
        lines.append(f"{label}: {detail} | {counts['wins']}/{TOTAL} wins, "
                     f"{TOTAL-counts['wins']} against, bar {BAR}/{TOTAL} {gate}")
    return "\n".join(lines)


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("judges", type=Path, nargs=2)
    parser.add_argument("--set", choices="AB")
    args = parser.parse_args()
    try:
        judges = [ratings(path.read_text(encoding="utf-8-sig")) for path in args.judges]
        for kind in args.set or "AB":
            key = json.loads((HERE / f"key-{kind}.json").read_text(encoding="utf-8"),
                             object_pairs_hook=unique_object)
            print(summarize(kind, key, judges))
    except (ValueError, KeyError, OSError) as exc:
        parser.error(str(exc))
