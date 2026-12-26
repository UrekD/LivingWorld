#!/usr/bin/env python3
"""Compare [LivingWorld:balance] facts in two logs; the last block for a scope wins."""

import re
import sys

LINE = re.compile(r"\[LivingWorld:balance\] scope=(\S+)\s+([A-Za-z0-9_]+)=(.*)")
NUMBER = re.compile(r"^[-+]?(?:\d+(?:\.\d*)?|\.\d+)(?:[eE][-+]?\d+)?")


def load(path):
    facts = {}
    with open(path, encoding="utf-8") as stream:
        for line in stream:
            match = LINE.search(line)
            if not match:
                continue
            scope, key, raw = match.groups()
            number = NUMBER.match(raw)
            if number:
                facts[(scope, key)] = (float(number.group()), raw.strip())
    return facts


def percent(before, after):
    if before == 0:
        return "n/a" if after == 0 else "inf"
    return f"{(after - before) / abs(before) * 100:+.2f}%"


def compare(before, after):
    scopes = sorted({scope for scope, _ in before} & {scope for scope, _ in after})
    if not scopes:
        old = {key: value for (_, key), value in before.items()}
        new = {key: value for (_, key), value in after.items()}
        scopes = ["*"]
        rows = [("*", key, old.get(key), new.get(key)) for key in sorted(set(old) | set(new))]
    else:
        rows = []
        for scope in scopes:
            keys = sorted({key for s, key in before if s == scope} |
                          {key for s, key in after if s == scope})
            rows.extend((scope, key, before.get((scope, key)), after.get((scope, key)))
                        for key in keys)
    for scope in scopes:
        print(f"## {scope}")
        print("metric | before | after | change %")
        print("--- | ---: | ---: | ---:")
        for row_scope, key, old, new in rows:
            if row_scope != scope:
                continue
            print(f"{key} | {old[1] if old else '—'} | {new[1] if new else '—'} | " +
                  (percent(old[0], new[0]) if old and new else "—"))


def main():
    if len(sys.argv) != 3:
        print(f"usage: {sys.argv[0]} <log before> <log after>", file=sys.stderr)
        return 2
    before, after = load(sys.argv[1]), load(sys.argv[2])
    if not before or not after:
        print("no [LivingWorld:balance] facts in one or both logs", file=sys.stderr)
        return 1
    compare(before, after)
    return 0


if __name__ == "__main__":
    sys.exit(main())
