"""Reproduce the held-out chronicle and World news samples offline."""
import argparse
from collections import defaultdict
import hashlib
import json
from pathlib import Path
import random
import re
import sys

if not __package__:
    sys.path.insert(0, str(Path(__file__).resolve().parents[1]))

from collect import COUNT, DAY, colony_name, date, read_save, season
from round2.phrases import forms, safe
from round2.rules import template

HERE = Path(__file__).parent
SEED = 1227
RAIDS = {"RaidEnded", "WarBandMarches", "RaidingPartyMarches"}
EXCLUDED = {"SettlementPlundered", "FairPlanned", "StoryBegins"}


def evidence(case):
    return [(e["date"], e["text"]) for e in case["facts"] + case.get("options", [])]


def round_one():
    data = json.loads((HERE.parent / "situations.json").read_text(encoding="utf-8"))
    return {event for kind in "AB" for case in data[kind] for event in evidence(case)}


def parties(row):
    return {row[k] for k in ("fa", "fb") if row.get(k, "-1") != "-1"}


def narrator(events, factions, colony):
    # A new trigger with up to five earlier records. Restrict context to
    # the same quadrum, including colony events before other neighbours.
    history = defaultdict(list)
    for row in events:
        fields = {k: factions[row["f" + k]] for k in "ab" if row.get("f" + k) in factions}
        if row.get("place"):
            fields["place"] = row["place"]
        fact = dict(kind=row["kind"], fields=fields, text=row["text"],
                    date=row["date"], player=row["player"])
        if not forms(fact):
            continue
        period = season(row["tick"])
        previous = history[period]
        if any(f == fact for f, _ in previous):
            continue
        ids = parties(row)
        related = [i for i, (f, group) in enumerate(previous) if ids & group]
        own = [i for i, (f, _) in enumerate(previous) if f["player"]]
        chosen = sorted(set(related + own), key=lambda i: (i not in own, -i))[:5]
        timeline = [previous[i][0] for i in sorted(chosen)] + [fact]
        previous.append((fact, ids))
        if len(chosen) < 2 or (own and not fact["player"] and not set(related) & set(own)):
            continue
        facts = [dict(f, id=f"F{i}", order=i) for i, f in enumerate(timeline, 1)]
        case = dict(colony=colony, season=period, trigger=facts[-1]["id"],
                    facts=sorted(facts, key=lambda f: not f["player"]))
        if template(case):
            yield case


def news(events, colony):
    # One four-way replay per new report. A report must have appeared as
    # a complete bullet, not a prefix of a truncated letter or a grouped raid.
    recent = []
    for i, row in enumerate(events):
        if not row["printed"] or row["player"] or row["kind"] in EXCLUDED:
            continue
        recent = [j for j in recent if row["tick"] - events[j]["tick"] < 15 * DAY
                  and events[j]["text"] != row["text"]]
        recent.append(i)
        if len(recent) < 4:
            continue
        selected = recent[-4:]
        involved = set().union(*(parties(events[j]) for j in selected))
        related = [e for j, e in enumerate(events[:i]) if j not in selected
                   and (e["player"] or parties(e) & involved)]
        context = related[-6:]
        raid = next((e for e in reversed(related) if e["player"] and e["kind"] in RAIDS
                     and e.get("fa") in involved), None)
        if raid and raid not in context:
            context = [raid] + context[-5:]
        if not context:
            continue
        raiders = {e["fa"] for e in context if e["player"] and e["kind"] in RAIDS
                   and e.get("fa", "-1") != "-1"}
        facts = [dict(date=e["date"], text=e["text"], player=e["player"]) for e in context]
        options = [dict(date=e["date"], text=e["text"], kind=e["kind"],
                        day=e["tick"] // DAY, own=e["player"] or bool(parties(e) & raiders))
                   for e in (events[j] for j in selected)]
        yield dict(colony=colony, as_of=row["date"], facts=facts, options=options)


def save_cases(rows, held_out):
    start = rows["start"][0]
    colony = colony_name(rows)
    if not safe(colony):
        return
    factions = {r.get("loadID", "0"): r["name"] for r in rows["factions"] if "name" in r}
    bullets = defaultdict(list)
    for arrival, lines in rows["letters"]:
        for line in lines:
            if line.startswith("• "):
                bullets[line[2:]].append(start + arrival)
    events = []
    for e in rows["entries"]:
        tick = int(e.get("t", 0))
        text = e.get("text", "")
        if (tick < start or not safe(text) or (date(tick), text) in held_out
                or e["def"] == "LW_StoryBegins"):
            continue
        events.append(dict(e, tick=tick, kind=e["def"].removeprefix("LW_"), date=date(tick),
                           player=e.get("player") == "True",
                           printed=any(0 <= t - tick <= 5 * DAY for t in bullets[text])))
    events.sort(key=lambda e: e["tick"])
    yield from narrator(events, factions, colony)
    yield from news(events, colony)


CHRONICLE = re.compile(r"\[LivingWorld:chronicle\] LW_(\w+): (.*)")
FOLLOW = re.compile(r"\[LivingWorld:census\] follow day=(\d+) id=(\d+) def=LW_(\w+) "
                    r"category=\w+ fa=(-?\d+) fb=(-?\d+) (queued|silent)\b")
LETTER = re.compile(r"\[LivingWorld:letter\] day=(\d+) World news: (.*)")


def logged_events(log, held_out):
    # Day is the census day since landing. Never infer a game date from a
    # wall clock. Without absolute dates exclude even undated text matches.
    old_text = {text for _, text in held_out}
    emitted, followed, bullets = defaultdict(list), defaultdict(list), defaultdict(list)
    if log.count("[LivingWorld:chronicle] LW_StoryBegins:") != 1:
        raise ValueError("Expected one landing in an autotest log")
    for pos, line in enumerate(log.partition("[LivingWorld:chronicle] LW_StoryBegins:")[2].splitlines()):
        if m := CHRONICLE.search(line):
            emitted[m[1]].append((pos, m[2]))
        elif m := FOLLOW.search(line):
            followed[m[3]].append((pos, int(m[1]), int(m[2]), m[4], m[5], m[6]))
        elif m := LETTER.search(line):
            for text in m[2].split("• ")[1:]:
                bullets[text.strip()].append((pos, int(m[1])))
    result = []
    for kind, records in followed.items():
        # Pair by occurrence within the same def only when both streams
        # are complete. Cross-check chronological order across defs below.
        if kind in EXCLUDED or len(records) != len(emitted[kind]):
            continue
        for (pos, text), (seen, day, uid, fa, fb, status) in zip(emitted[kind], records):
            if pos >= seen or text in old_text or not safe(text):
                continue
            printed = status == "queued" and any(
                pos < i and 0 <= t - day <= 5 for i, t in bullets[text])
            result.append(dict(pos=pos, uid=uid, tick=day * DAY, date=f"Day {day}",
                               text=text, kind=kind, fa=fa, fb=fb, player=False, printed=printed))
    result.sort(key=lambda e: e["pos"])
    if any(a["uid"] >= b["uid"] or a["tick"] > b["tick"] for a, b in zip(result, result[1:])):
        raise ValueError("Inconsistent chronicle and census order")
    return result


def freeze(paths, seed):
    held_out = round_one()
    pools = {"A": {}, "B": {}}
    sources = []
    for path in sorted(set(paths)):
        if any("golden-saves/user" in str(p) for p in (path.absolute(), path.resolve())):
            raise ValueError("Private save excluded")
        if path.suffix == ".log":
            data = path.read_bytes()
            digest = hashlib.sha256(data).hexdigest()
            cases = news(logged_events(data.decode("utf-8"), held_out), "Colony")
        elif path.suffix == ".rws":
            digest, rows = read_save(path)
            cases = save_cases(rows, held_out)
        else:
            raise ValueError("Expected a save or census log")
        if digest in sources:
            continue
        sources.append(digest)
        for case in cases:
            if held_out.intersection(evidence(case)):
                raise ValueError("Round one overlap")
            if "options" in case:
                key = tuple(sorted((o["date"], o["text"]) for o in case["options"]))
                pools["B"].setdefault(key, case)
            else:
                trigger = next(f for f in case["facts"] if f["id"] == case["trigger"])
                pools["A"].setdefault((trigger["date"], trigger["text"]), case)

    rng = random.Random(seed)
    result = dict(seed=seed, sources=sources)
    for kind, pool in pools.items():
        print(f"{kind}: {len(pool)} candidates, freezing {min(len(pool), COUNT)}/{COUNT}")
        remaining = list(pool.values())
        rng.shuffle(remaining)
        used = set()
        chosen = result[kind] = []
        while remaining and len(chosen) < COUNT:
            case = min(remaining, key=lambda c: len(used.intersection(evidence(c))))
            remaining.remove(case)
            used.update(evidence(case))
            chosen.append(case)
        rng.shuffle(chosen)
        for i, case in enumerate(chosen, 1):
            case["id"] = f"{kind}{i:02}"
            if kind == "B":
                rng.shuffle(case["options"])
                for key, option in zip("ABCD", case["options"]):
                    option["id"] = key
    return result


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("sources", type=Path, nargs="+")
    parser.add_argument("--seed", type=int, default=SEED)
    parser.add_argument("--out", type=Path, required=True)
    args = parser.parse_args()
    sample = freeze(args.sources, args.seed)
    with args.out.open("x", encoding="utf-8") as out:
        print(json.dumps(sample, ensure_ascii=False, indent=2), file=out)
