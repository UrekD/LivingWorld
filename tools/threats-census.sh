#!/usr/bin/env bash
# Threats to towns over years of the live game (specs/town-threats.md, slice 1a): plan "threats-census" in three worlds,
# on the usual planet (about 110 towns) and on a full one (about 900), one run after the other, then one line per size.
# Usage: tools/threats-census.sh [days, default 600: ten years] [both|normal|big, default both]
# Env: LW_CENSUS_SEEDS (default "livingworld threats-b threats-c"), LW_CENSUS_MODS (the save-data folder whose
#      Config/ModsConfig.xml is copied, default .work/savedata), RW_TIMEOUT (seconds per run, default 43200) and what
#      tools/autotest.sh reads.
# Output: .work/run/threats-census-<size>-<seed>.log, with a line per year. Goals: 1.2 to 2.3 threats a year near the
# colony as the mean of three worlds with three or more towns near it, no faction of two or more towns loses over 5 % of its people a year,
# and no day has two letters about threats. The letters a year and those a caravan could have answered in time are only told,
# and so are the last two for every threat near the colony, as if each town there were a friend's (a colony that nobody plays has hardly a friend).
# Every seed counts once per size: a seed named twice is refused, a run without exactly one summary of its own seed fails.
# Exit: 0 when all runs passed and the goals are met, 1 otherwise.
set -uo pipefail
root=$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)
days=${1:-600}
which=${2:-both}
[[ $# -le 2 && $days =~ ^[1-9][0-9]*$ && $which =~ ^(both|normal|big)$ ]] || { sed -n '4,7p' "${BASH_SOURCE[0]}" >&2; exit 1; }
mods=${LW_CENSUS_MODS:-$root/.work/savedata}/Config/ModsConfig.xml
[[ -f $mods ]] || { echo "[threats-census] no $mods" >&2; exit 1; }
read -r -a seeds <<< "${LW_CENSUS_SEEDS:-livingworld threats-b threats-c}"
for seed in "${seeds[@]}"; do
  [[ $seed =~ ^[A-Za-z0-9-]+$ ]] || { echo "[threats-census] '$seed' is no seed of letters, digits and dashes" >&2; exit 1; }
done
twice=$(printf '%s\n' "${seeds[@]}" | sort | uniq -d | tr '\n' ' ')
[[ -z $twice ]] || { echo "[threats-census] seeds named twice: $twice" >&2; exit 1; }
sizes=(normal big)
[[ $which == both ]] || sizes=("$which")
savedata=$root/.work/savedata-threats-census
mkdir -p "$root/.work/run" "$savedata/Config"
cp "$mods" "$savedata/Config/ModsConfig.xml"
failed=0
logs=()
for size in "${sizes[@]}"; do
  for seed in "${seeds[@]}"; do
    log=$root/.work/run/threats-census-$size-$seed.log
    rm -f "$log"
    echo "[threats-census] $size world, seed $seed: $days days" >&2
    if LIVINGWORLD_THREATS_WORLD=$size LIVINGWORLD_SEED=$seed RW_SAVEDATA=$savedata RW_LOG=$log RW_TIMEOUT=${RW_TIMEOUT:-43200} \
        "$root/tools/autotest.sh" "$days" threats-census > /dev/null; then
      logs+=("$size=$seed=$log")
    else
      echo "[threats-census] $size world, seed $seed did not pass and is left out: $log" >&2
      failed=1
    fi
  done
done
python3 -I - "${sizes[*]}" "${#seeds[@]}" ${logs[@]+"${logs[@]}"} <<'PY' || failed=1
import re
import sys

KINDS = ('Manhunters', 'Insects', 'Mechanoids')
runs = {size: [] for size in sys.argv[1].split()}
asked = int(sys.argv[2])
ok = True
for arg in sys.argv[3:]:
    size, seed, path = arg.split('=', 2)
    with open(path, encoding='utf-8', errors='replace') as file:
        lines = re.findall(r'\[LivingWorld:threats-census\] tick=\d+ summary (.*)', file.read())
    if len(lines) != 1:
        print(f'[threats-census] {len(lines)} summary lines in {path}, not one', file=sys.stderr)
        ok = False
        continue
    row = dict(part.split('=', 1) for part in lines[0].split())
    if row['seed'] != seed or any(other['seed'] == row['seed'] for other in runs[size]):
        print(f"[threats-census] the summary in {path} is of seed {row['seed']}, not one of seed {seed} alone", file=sys.stderr)
        ok = False
        continue
    runs[size].append(row)

for size, rows in runs.items():
    for row in rows:
        row['rate'] = int(row['near']) * 60 / max(1, int(row['days']))
        print(f"[threats-census] {size} seed={row['seed']} towns={row['towns']} days={row['days']} near/year={row['rate']:.2f} neartowns={row['neartowns']} "
              f"nearfree={row['nearfree']} won={row['won']} lost={row['lost']} letters/year={int(row['letters']) * 60 / max(1, int(row['days'])):.2f} intime={row['intime']}/{row['letters']} lines={row['lines']} mostaday={row['lettersaday']} nearintime={row['nearintime']}/{row['near']} nearmostaday={row['nearaday']} "
              f"mostlost={float(row['mostlost']):.2f}% ({row['mostlostby']}) refused={row['refused']}")
    exposed = max(1, sum(int(row['days']) for row in rows))
    kinds = ' '.join(f"{where}.{kind}={sum(int(row[f'{where}.{kind}']) for row in rows) * 60 / exposed:.2f}" for where in ('near', 'far') for kind in KINDS)
    judged = [row['rate'] for row in rows if float(row['neartowns']) >= 3]
    misses = [] if len(rows) == asked else [f'{len(rows)} of {asked} worlds have a summary']
    if len(judged) < 3:
        misses.append(f'only {len(judged)} worlds have three or more towns near the colony, three are needed (other seeds: LW_CENSUS_SEEDS)')
    elif not 1.2 <= sum(judged) / len(judged) <= 2.3:
        misses.append(f'{sum(judged) / len(judged):.2f} threats a year near the colony, not 1.2 to 2.3')
    misses += [f"seed {row['seed']}: {row['lettersaday']} letters on one day" for row in rows if int(row['lettersaday']) > 1]
    misses += [f"seed {row['seed']}: a faction of two or more towns lost {float(row['mostlost']):.4f} % of its people in a year ({row['mostlostby']})" for row in rows if float(row['mostlost']) > 5]
    print(f'[threats-census] {size}: per year {kinds}; ' + ('goals met' if not misses else 'MISSED: ' + '; '.join(misses)))
    ok = ok and not misses
sys.exit(0 if ok else 1)
PY
exit "$failed"
