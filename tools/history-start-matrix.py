#!/usr/bin/env python3
"""Check five named 1 history-start game logs from history-start-copies.py.

Pass logs in order: absent, unfinished, done, stepped, late. At release, include
--deep LOG from an additional named load of a completed 550-year world.
"""
import argparse
from collections import Counter
from pathlib import Path
import re

# Actual XML at load, independently of the resolved flag and generation policy.
# tick, historyDone, lastDailyTick, existing story beginnings, expected starts
CASES = {
    'absent': (59999, 'absent', 'missing', 0, 0),
    'unfinished': (59999, 'false', 'missing', 0, 1),
    'done': (59999, 'true', 'missing', 1, 0),
    'stepped': (59999, 'false', '7', 0, 0),
    'late': (60000, 'false', 'missing', 0, 0),
}
KINDS = ('ruler', 'town', 'war', 'entry', 'legend', 'route', 'backoff')


def check(case, path):
    lines = path.read_text(errors='replace').splitlines()

    def one(marker):
        matches = [line.split(marker, 1)[1] for line in lines if marker in line]
        if len(matches) != 1:
            raise ValueError(f'{path}: expected one {marker}, got {len(matches)}')
        return matches[0].strip()

    if (any('[LivingWorld:test] FAIL' in line for line in lines)
            or not one('[LivingWorld:test] PASS plan=').startswith('history-start days=1 errors=0 ')):
        raise ValueError(f'{path}: failed history-start run')
    raw = dict(pair.split('=', 1) for pair in one('[LivingWorld:test] HL6b ').split())
    shape = int(raw['tick']), raw['flag'], raw['daily'], int(raw['beginnings'])
    if case == 'deep':
        starts = 0
        if shape[1] != 'true' or shape[3] != 1 or not -550 * 3600000 <= int(raw['oldestTown']) < -549 * 3600000:
            raise ValueError(f'{path}: expected completed 550-year input, got {raw}')
    else:
        expected = CASES[case]
        starts = expected[-1]
        if shape != expected[:-1]:
            raise ValueError(f'{path}: expected {case} {expected[:-1]}, got {shape}')

    def passed(name):
        return one(f'[LivingWorld:upgrade] PASS history-{name}: ')

    if passed('coverage') != 'comparisons=2 first ticks=2':
        raise ValueError(f'{path}: missing paused comparisons or first ticks')
    end = passed('end')
    if end != f'done=True generated={starts} beginnings={starts} wanted={starts}':
        raise ValueError(f'{path}: expected {starts} starts, got {end}')
    counts = Counter()
    for phase in ('input', 'reload'):
        rows = dict(re.findall(r'\b(\w+)=(\d+)\b', passed(phase)))
        if phase == 'input' and bool(int(rows.get('entry', 0))) != (case in ('done', 'deep')):
            raise ValueError(f'{path}: unexpected prior chronicle for {case}')
        counts.update({kind: int(rows.get(kind, 0)) for kind in KINDS})
    print(f'{case} starts={starts} {dict(counts)}')
    return counts


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    for case in CASES:
        parser.add_argument(case, type=Path)
    parser.add_argument('--deep', type=Path, help='additional completed 550-year load for the release gate')
    args = parser.parse_args()
    total = Counter()
    for case, path in vars(args).items():
        if path:
            total.update(check(case, path))
    missing = [k for k in KINDS if not total[k]]
    if missing:
        raise ValueError('no compared records for ' + ', '.join(missing))
    print('PASS HL6b matrix', 'including 550 years' if args.deep else '(five fixtures)')


if __name__ == '__main__':
    try:
        main()
    except (OSError, KeyError, ValueError) as error:
        raise SystemExit(f'FAIL {error}')
