"""Freeze two small, reproducible samples from Living World saves."""
import argparse
from collections import defaultdict
import hashlib
import json
from pathlib import Path
import random
import xml.etree.ElementTree as ET

DAY = 60_000
SEASONS = ("Aprimay", "Jugust", "Septober", "Decembary")
COUNT = 40
COMPONENT = "LivingWorld.LivingWorldComponent"


def season(tick):
    year, quarter = divmod(tick // (15 * DAY), 4)
    return f"{SEASONS[quarter]} {5500 + year}"


def date(tick):
    return f"{tick // DAY % 15 + 1} {season(tick)}"


def xml_events(stream, digest):
    # RimWorld writes UTF-8. Reject wide encodings and DTDs before feeding
    # the parser, including a declaration split across two buffers.
    parser = ET.XMLPullParser(("start", "end"))
    tail = b""
    while chunk := stream.read(65536):
        digest.update(chunk)
        if b"\0" in chunk or b"<!DOCTYPE" in tail + chunk:
            raise ValueError("Unsupported XML encoding or DTD")
        tail = chunk[-8:]
        parser.feed(chunk)
        yield from parser.read_events()
    parser.close()


def read_save(path):
    for candidate in (path.absolute(), path.resolve()):
        if any(p.name == "user" and p.parent.name == "golden-saves"
               for p in candidate.parents):
            raise ValueError("Private save excluded")
    digest = hashlib.sha256()
    rows = defaultdict(list)
    stack = []
    component = capture = None
    with path.open("rb") as stream:
        for action, node in xml_events(stream, digest):
            if action == "start":
                stack.append(node)
                if len(stack) > 128:
                    raise ValueError("XML nesting limit exceeded")
                if capture:
                    continue
                if node.get("Class") == COMPONENT:
                    component = len(stack)
                if node.tag == "gameStartAbsTick":
                    capture = ("start", node)
                elif node.tag == "li":
                    parent = stack[-2].tag
                    if component and (
                        (len(stack) == component + 2 and parent in {"legends", "wars", "figures"})
                        or (len(stack) == component + 3 and parent == "entries"
                            and stack[-3].tag == "chronicle")
                    ):
                        capture = (parent, node)
                    elif parent == "allFactions":
                        capture = ("factions", node)
                    elif parent == "worldObjects" and node.get("Class") == "Settlement":
                        capture = ("towns", node)
                    elif parent == "archivables" and node.get("Class") == "StandardLetter":
                        capture = ("letters", node)
                continue

            if component == len(stack):
                component = None
            stack.pop()
            if capture:
                kind, root = capture
                if node is not root:
                    continue
                capture = None
                if kind == "start":
                    rows[kind].append(int(node.text or 0))
                elif kind == "letters":
                    if node.findtext("label") == "World news":
                        rows[kind].append((int(node.findtext("arrivalTick", "0")),
                                           node.findtext("text", "").splitlines()))
                else:
                    row = {e.tag: e.text for e in node if not len(e) and e.text}
                    if kind == "entries":
                        row["figures"] = [f.text for f in node.findall("figures/li")]
                    rows[kind].append(row)
            if stack:
                stack[-1].remove(node)
            node.clear()
    return digest.hexdigest(), rows


def colony_name(rows):
    players = {f"Faction_{f.get('loadID', '0')}" for f in rows["factions"]
               if f.get("def", "").startswith("Player")}
    return next((t["nameInt"] for t in rows["towns"]
                 if t.get("faction") in players and t.get("nameInt")), "Colony")


def names_in_save(rows):
    # Only use names also present verbatim in a selected line. Never
    # substitute end-of-save owners, titles or names into historical facts.
    names = set()
    for kind, fields in (("factions", ("name",)), ("towns", ("nameInt",)),
                         ("figures", ("name", "homeName")), ("wars", ("nameA", "nameB")),
                         ("legends", ("place", "nameA", "nameB"))):
        names.update(r[k] for r in rows[kind] for k in fields if r.get(k, "")[:1].isupper())
    return sorted(names)


def links(e):
    keys = {("people", e[k]) for k in ("fa", "fb") if e.get(k, "-1") != "-1"}
    keys.update(("figure", f) for f in e["figures"] if f)
    keys.update(("cause", e[k]) for k in ("id", "cause") if e.get(k, "-1") != "-1")
    if "place" in e:
        keys.add(("town", e["place"]))
    return keys


def facts(events):
    ids = {e["id"]: f"F{i}" for i, e in enumerate(events, 1) if "id" in e}
    result = []
    for i, e in enumerate(events, 1):
        fact = dict(id=f"F{i}", date=date(e["tick"]), text=e["text"])
        if e.get("cause") in ids:
            fact["caused_by"] = ids[e["cause"]]
        result.append(fact)
    return result


def narrator(events, rng):
    # Start with a shared subject. Grow sparse threads only through an
    # existing link, never by padding with nearby unrelated records.
    buckets = defaultdict(list)
    for i, e in enumerate(events):
        for key in sorted(links(e)):
            buckets[key].append(i)
    groups = [indices for indices in buckets.values() if len(indices) >= 2]
    rng.shuffle(groups)
    groups.sort(key=lambda g: (len(g) >= 6, any(events[i]["player"] for i in g), len(g)),
                reverse=True)
    for indices in groups:
        group = set(indices[:14])
        while len(group) < 6:
            neighbours = {n for i in group for key in links(events[i]) for n in buckets[key]}
            if neighbours == group:
                break
            group.add(rng.choice(sorted(neighbours - group)))
        if len(group) >= 6:
            return facts([events[i] for i in sorted(group)])


def director(events, letters, start):
    # Exact, stand-alone bullets establish that the mod can print each
    # candidate. A replay may combine issues within the 15-day setting.
    printed = defaultdict(list)
    for arrival, lines in letters:
        for line in lines:
            if line.startswith("• "):
                printed[line[2:]].append(start + arrival)
    news = []
    for i, e in enumerate(events):
        tick = e["tick"]
        if e["player"] or e.get("def") in {"LW_SettlementPlundered", "LW_FairPlanned"}:
            continue
        if not any(0 <= t - tick < 5 * DAY for t in printed[e["text"]]):
            continue
        news = [j for j in news if tick - events[j]["tick"] < 15 * DAY
                and events[j]["text"] != e["text"]]
        news.append(i)
        if len(news) < 4:
            continue
        choices = news[-4:]
        recent = [events[j] for j in range(max(0, i - 15), i) if j not in choices][-12:]
        if len(recent) >= 8 and any(r["player"] for r in recent):
            options = [dict(date=date(events[j]["tick"]), text=events[j]["text"]) for j in choices]
            yield dict(as_of=date(tick), facts=facts(recent), options=options)


def samples(rows, rng):
    start = next(iter(rows["start"]), 0)
    events = []
    for e in rows["entries"]:
        tick = int(e.get("t", 0))
        if tick >= start and e.get("text") and e.get("def") != "LW_StoryBegins":
            events.append(dict(e, tick=tick, player=e.get("player") == "True"))
    events.sort(key=lambda e: e["tick"])
    colony = colony_name(rows)
    names = names_in_save(rows)
    seasons = defaultdict(list)
    for e in events:
        seasons[season(e["tick"])].append(e)
    for when, group in seasons.items():
        if thread := narrator(group, rng):
            yield "A", dict(colony=colony, season=when, facts=thread,
                            names=[n for n in names if any(n in f["text"] for f in thread)])
    for menu in director(events, rows["letters"], start):
        yield "B", dict(colony=colony, **menu)


def collect(paths, seed):
    rng = random.Random(seed)
    pools = {"A": {}, "B": {}}
    seen = set()
    for path in sorted(set(paths)):
        digest, rows = read_save(path)
        if digest in seen or len(rows["entries"]) < 200:
            continue
        seen.add(digest)
        print(f"Source {len(seen)}", *(f"{k}={len(rows[k])}" for k in
              ("entries", "legends", "factions", "towns", "figures", "wars", "letters")))
        for kind, case in samples(rows, rng):
            key = tuple((f["date"], f["text"]) for f in case.get("options", case["facts"]))
            pools[kind].setdefault(key, case)
    result = {"seed": seed}
    for kind, pool in pools.items():
        print(f"{kind} candidates: {len(pool)}")
        if len(pool) < COUNT:
            raise ValueError(f"Need {COUNT} distinct {kind} cases, found {len(pool)}")
        keys = list(pool)
        rng.shuffle(keys)
        used = set()
        result[kind] = []
        for _ in range(COUNT):
            # Break ties by seeded order, preferring new evidence.
            key = min(keys, key=lambda k: len(used.intersection(k)))
            keys.remove(key)
            used.update(key)
            result[kind].append(pool[key])
        rng.shuffle(result[kind])
        for i, case in enumerate(result[kind], 1):
            case["id"] = f"{kind}{i:02}"
            if kind == "B":
                rng.shuffle(case["options"])
                for key, option in zip("ABCD", case["options"]):
                    option["id"] = key
    return result


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("saves", type=Path, nargs="+")
    parser.add_argument("--seed", type=int, default=1219)
    parser.add_argument("--out", type=Path, default=Path("situations.json"))
    args = parser.parse_args()
    try:
        cases = collect(args.saves, args.seed)
        args.out.write_text(json.dumps(cases, indent=2, ensure_ascii=False) + "\n", encoding="utf-8")
    except (ValueError, ET.ParseError, OSError) as exc:
        parser.error(str(exc))
