#!/usr/bin/env bash
# The Reeve against Cassandra on one saved colony (specs/storyteller-reeve.md sections 7 and 9): plan "reeve-census" for
# both storytellers at three start offsets, six runs one after the other, then one table: the two storytellers side by
# side at each offset, and all offsets together (only those that both played).
# Usage: tools/reeve-census.sh <save data folder> <save name without .rws> [measured days, default 60]
#        tools/reeve-census.sh --logs <log>...   only the table, of runs played elsewhere (one that did not pass is named)
# The folder is the game's save-data folder with Config/ModsConfig.xml and Saves/<name>.rws. Give it a COPY: each run
# also writes its own save there. The colony needs big threats on, a friendly faction and parties on.
# Env: LW_CENSUS_OFFSETS (default "0 4 8": the days under Cassandra before the counting begins), RW_TIMEOUT (seconds per
#      run, default 7200) and what tools/autotest.sh reads.
# Output: .work/run/reeve-census-<storyteller>-<offset>.log. Exit: 0 when all runs passed, 1 when one is missing or failed.
set -uo pipefail
root=$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)

report() { # the offsets asked for (empty: those in the logs), then the logs
  python3 -I - "$@" <<'PY'
import re
import statistics
import sys

KINDS = ('traders', 'visitors', 'raids')
SOURCES = ('storyteller', 'intro', 'othercomp', 'quest', 'queued', 'invited', 'neighbours')
ARMS = ('Cassandra', 'LW_Reeve')
runs, bad = {}, False
for path in sys.argv[2:]:
    with open(path, encoding='utf-8', errors='replace') as file:
        text = file.read()
    lines = re.findall(r'\[LivingWorld:reeve-census\] tick=\d+ summary (.*)', text)
    if len(lines) != 1:
        print(f'[reeve-census] {len(lines)} summary lines, left out: {path}', file=sys.stderr)
        bad = True
        continue
    if '[LivingWorld:test] PASS' not in text:
        print(f'[reeve-census] counted, but the run did not pass: {path}', file=sys.stderr)
        bad = True
    run = dict(part.split('=', 1) for part in lines[0].split())
    key = int(run['offset']), run['arm']
    if key in runs:
        print(f'[reeve-census] a second run of {key[1]} at offset {key[0]} is left out: {path}', file=sys.stderr)
        bad = True
        continue
    runs[key] = run
offsets = [int(v) for v in sys.argv[1].split()] or sorted({offset for offset, _ in runs})
both = [offset for offset in offsets if all((offset, arm) in runs for arm in ARMS)]
columns = [[runs[offset, arm]] if (offset, arm) in runs else [] for offset in offsets for arm in ARMS]
columns += [[runs[offset, arm] for offset in both] for arm in ARMS]


def exposed(rows):
    return sum(float(row['exposed']) for row in rows)


def total(rows, key):
    return sum(int(row[key]) for row in rows)


def values(rows, key):
    return [v for row in rows for v in row[key].split(',') if v]


def rate(key):
    return lambda rows: f'{total(rows, key) * 60 / exposed(rows):.2f}' if exposed(rows) else 'none'


def count(*keys):
    return lambda rows: '/'.join(str(total(rows, key)) for key in keys)


def middle(key):
    return lambda rows: f'{statistics.median(map(float, values(rows, key))):.2f} ({len(values(rows, key))})' if values(rows, key) else 'none'


def spread(key):
    def cell(rows):
        found = [float(v) for v in values(rows, key)]
        return f'{min(found):.2f}..{statistics.median(found):.2f}..{max(found):.2f}' if found else 'none'
    return cell


def different(key):
    return lambda rows: str(len({v.split('*')[0] for v in values(rows, key)} - {'-1'}))


def plain(key):
    return lambda rows: ' '.join(row[key] for row in rows)


table = [('days counted', lambda rows: f'{exposed(rows):.1f}'), ('survived', lambda rows: f"{total(rows, 'survived')} of {len(rows)}")]
for kind in KINDS:
    table.append((f'{kind} arrived per 60 days', rate(f'{kind}.arrived')))
    table += [(f'{kind} sent per 60 days, {source}', rate(f'{kind}.{source}')) for source in SOURCES if any(total(rows, f'{kind}.{source}') for rows in columns)]
    if kind != 'raids':
        table.append((f'{kind} slots/barred', count(f'{kind}.slots', f'{kind}.barred')))
    table.append((f'{kind} refused/nobody', count(f'{kind}.refused', f'{kind}.nobody')))
    table.append((f'{kind} walked/direct', count(f'{kind}.walked', f'{kind}.direct')))
    table.append((f'{kind} arrived/lost/on the road', count(f'{kind}.arrived', f'{kind}.lost', f'{kind}.onroad')))
table += [
    ('big/small threats', count('threats.big', 'threats.small')),
    ('merchant factions that came', different('merchants')),
    ('visitor factions that came', different('guests')),
    ('factions chosen', different('chosen')),
    ('towns of origin', different('origins')),
    ('legal factions per choice, median (n)', middle('legal')),
    ('tiles from the town, median (n)', middle('tiles')),
    ('storyteller raid points on arrival, median (n)', middle('raidpoints')),
    ('other raid points on arrival, median (n)', middle('otherraidpoints')),
    ('connectedness, least..median..most', spread('connectedness')),
    ('towns that could send, least..median..most', spread('towns')),
    ('days without a friendly faction', count('closeddays')),
    ('daily checks stood down', count('gated')),
    ('colonists', plain('colonists')),
    ('wealth', plain('wealth')),
    ('adaptation days', plain('adaptdays')),
]
heads = [f'{offset} {arm}' for offset in [*offsets, 'all'] for arm in ARMS]
print('| | ' + ' | '.join(heads) + ' |')
print('| --- |' + ' --- |' * len(heads))
for name, cell in table:
    print(f'| {name} | ' + ' | '.join(cell(rows) if rows else '' for rows in columns) + ' |')
sys.exit(bad or not both or len(both) != len(offsets))
PY
}

if [[ ${1:-} == --logs ]]; then
  shift
  (( $# )) || { echo "[reeve-census] no logs" >&2; exit 1; }
  report "" "$@"
  exit
fi
if (( $# < 2 || $# > 3 )); then sed -n '5,10p' "${BASH_SOURCE[0]}" >&2; exit 1; fi
savedata=$(realpath -m -- "$1")
save=$2
days=${3:-60}
[[ $days =~ ^[1-9][0-9]*$ ]] || { echo "[reeve-census] '$days' is no number of days" >&2; exit 1; }
[[ -f $savedata/Saves/$save.rws ]] || { echo "[reeve-census] no save $savedata/Saves/$save.rws" >&2; exit 1; }
read -r -a offsets <<< "${LW_CENSUS_OFFSETS:-0 4 8}"
for offset in "${offsets[@]}"; do
  [[ $offset =~ ^(0|[1-9][0-9]*)$ ]] || { echo "[reeve-census] '$offset' is no number of days" >&2; exit 1; }
done
mkdir -p "$root/.work/run"
failed=0
logs=()
for offset in "${offsets[@]}"; do
  for arm in Cassandra LW_Reeve; do
    log=$root/.work/run/reeve-census-$arm-$offset.log
    rm -f "$log"
    echo "[reeve-census] $arm, offset $offset: $days days" >&2
    if LIVINGWORLD_STORYTELLER=$arm LIVINGWORLD_REEVE_OFFSET=$offset RW_SAVEDATA=$savedata RW_LOG=$log RW_TIMEOUT=${RW_TIMEOUT:-7200} \
        "$root/tools/autotest.sh" "$((days + offset))" reeve-census "-livingworld-loadsave=$save" > /dev/null; then
      logs+=("$log")
    else
      echo "[reeve-census] $arm, offset $offset did not pass and is left out: $log" >&2
      failed=1
    fi
  done
done
report "${offsets[*]}" ${logs[@]+"${logs[@]}"} || failed=1
exit "$failed"
