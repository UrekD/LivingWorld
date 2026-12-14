#!/usr/bin/env python3
"""Collect one release-window sample, or compare two complete sets.

  history-centuries.py collect DIR YEARS SEED REPEAT
  history-centuries.py compare BASELINE_DIR CANDIDATE_DIR

Use the same private RW_GAME_DIR and a separate output directory per build.
The caller links/builds the desired mod and supplies the all-DLC ModsConfig
via RW_SAVEDATA. Run from that checkout. Collection never relinks or builds.
The first collection pins dll.sha256 in each build directory. Compare uses
those pins unless --baseline-sha256 and/or --candidate-sha256 are supplied.
"""
import argparse
import hashlib
import json
import math
import os
from pathlib import Path
import re
import shutil
import statistics
import subprocess
import time
from xml.etree import ElementTree

SEEDS = ('livingworld', 'splits-ridge', 'splits-river')
LENGTHS = (100, 300, 500, 550)
TOTALS = ('warsStarted', 'battles', 'captures', 'rebellions', 'defeated')
MEANS = ('settlements', 'factionsAlive')
CHECKPOINTS = ('start: tick', 'reloaded save')
SAVE = 'data/Saves/LivingWorldAutotest.rws'


def sample(folder, years, seed, repeat):
    return folder / f'{years}-{seed}-{repeat}'


def sha256(path):
    with path.open('rb') as stream:
        return hashlib.file_digest(stream, 'sha256').hexdigest()


def build_hash(folder, supplied=None):
    value = supplied if supplied is not None else (folder / 'dll.sha256').read_text().strip()
    if not re.fullmatch('[a-fA-F0-9]{64}', value):
        raise ValueError(f'{folder}: invalid DLL hash')
    return value.lower()


def validate(folder, record, years, seed, repeat, dll):
    if (record['years'], record['seed'], record['repeat']) != (years, seed, repeat):
        raise ValueError(f'{folder}: unexpected sample coordinates')
    if record['dll'] != dll:
        raise ValueError(f'{folder}: wrong DLL hash')
    times = record['seconds']
    if (not isinstance(times, dict)
            or not all(type(times.get(k)) in (int, float) and math.isfinite(times[k]) for k in CHECKPOINTS)
            or not 0 < times[CHECKPOINTS[0]] <= times[CHECKPOINTS[1]]):
        raise ValueError(f'{folder}: missing or invalid wall-time checkpoints')
    save = folder / SAVE
    if ElementTree.parse(save).findtext('game/world/info/seedString') != seed:
        raise ValueError(f'{folder}: wrong saved world seed, expected {seed}')
    if (record['save_bytes'] != save.stat().st_size or record['save_sha256'] != sha256(save)
            or record['log_sha256'] != sha256(folder / 'game.log')
            or record['VmHWM_kB'] != int((folder / 'VmHWM-kB').read_text())):
        raise ValueError(f'{folder}: collected artifacts changed')
    return read(folder, years)


def collect(args):
    folder = sample(args.folder.resolve(), args.years, args.seed, args.repeat)
    config = Path(os.environ['RW_SAVEDATA']) / 'Config/ModsConfig.xml'
    mods = ElementTree.parse(config).findall('activeMods/li')
    if [m.text.lower() for m in mods] != ['brrainz.harmony', 'ludeon.rimworld',
            *['ludeon.rimworld.' + pack for pack in ('royalty', 'ideology', 'biotech', 'anomaly', 'odyssey')],
            'urekd.livingworld']:
        raise ValueError(f'expected all-DLC Living World profile in {config}')
    if Path(os.environ['RW_GAME_DIR'], 'Mods/LivingWorld').resolve() != Path('Mods/LivingWorld').resolve():
        raise ValueError('link the private game directory to the build being measured')
    dll = Path('Mods/LivingWorld/Assemblies/LivingWorld.dll')
    digest = sha256(dll)
    folder.parent.mkdir(parents=True, exist_ok=True)
    try:
        with (folder.parent / 'dll.sha256').open('x') as pin:
            pin.write(digest + '\n')
    except FileExistsError:
        if build_hash(folder.parent) != digest:
            raise ValueError(f'{folder.parent}: another DLL is already pinned')
    data = folder / 'data'
    folder.mkdir()
    (data / 'Config').mkdir(parents=True)
    shutil.copyfile(config, data / 'Config/ModsConfig.xml')
    load = os.getloadavg()
    boot = Path('/proc/sys/kernel/random/boot_id').read_text().strip()
    identity = None
    env = {k: v for k, v in os.environ.items() if not k.startswith('LIVINGWORLD_')}
    env.update(RW_LOG=str(folder / 'game.log'), RW_SAVEDATA=str(data), RW_TIMEOUT='3600',
               LIVINGWORLD_SEED=args.seed, LIVINGWORLD_DETERMINISM='1',
               LIVINGWORLD_HISTORY_YEARS=str(args.years))
    marker = os.fsencode('-savedatafolder=' + str(data))
    peak = 0
    checkpoints = {}
    start = None
    offset = 0
    with (folder / 'run.out').open('w') as stream:
        with subprocess.Popen(['tools/autotest.sh', '1', 'history-long'], env=env,
                              stdout=stream, stderr=subprocess.STDOUT) as proc:
            while proc.poll() is None:
                for path in Path('/proc').glob('[0-9]*/comm'):
                    try:
                        if path.read_text().strip() != 'RimWorld':
                            continue
                        if marker not in path.with_name('cmdline').read_bytes().split(b'\0'):
                            continue
                        m = re.search(rb'VmHWM:\s+(\d+) kB', path.with_name('status').read_bytes())
                        if m:
                            # Linux /proc/PID/stat field 22 is the process start in boot ticks.
                            ticks = path.with_name('stat').read_text().rsplit(')', 1)[1].split()[19]
                            current = f'{boot}:{path.parent.name}:{ticks}'
                            if identity is not None and current != identity:
                                raise ValueError(f'{folder}: multiple matching game processes')
                            identity = current
                            peak = max(peak, int(m[1]))
                            if start is None:
                                start = time.monotonic()
                    except (OSError, UnicodeError):
                        continue  # process exited between reads
                if start is not None and len(checkpoints) < 2 and (folder / 'game.log').exists():
                    with (folder / 'game.log').open('rb') as log:
                        log.seek(offset)
                        for line in log:
                            if not line.endswith(b'\n'):
                                log.seek(-len(line), 1)
                                break
                            for key in CHECKPOINTS:
                                if b'[LivingWorld:test] ' + key.encode() in line:
                                    checkpoints.setdefault(key, round(time.monotonic() - start, 1))
                        offset = log.tell()
                time.sleep(1)
    (folder / 'VmHWM-kB').write_text(f'{peak}\n')
    if proc.returncode:
        raise SystemExit(f'{folder}: autotest exited {proc.returncode}')
    if not identity or sha256(dll) != digest:
        raise ValueError(f'{folder}: missing process or DLL changed during collection')
    save = folder / SAVE
    record = dict(process=identity, years=args.years, seed=args.seed, repeat=args.repeat,
                  dll=digest, load=load, seconds=checkpoints, VmHWM_kB=peak,
                  save_bytes=save.stat().st_size, save_sha256=sha256(save),
                  log_sha256=sha256(folder / 'game.log'))
    result = validate(folder, record, args.years, args.seed, args.repeat, digest)
    (folder / 'complete.json').write_text(json.dumps(record, indent=2) + '\n')
    print(folder, result)


def field(line, key):
    match = re.search(rf'\b{key}=(\d+)\b', line)
    if not match:
        raise ValueError(f'missing {key} in {line[:100]}')
    return int(match[1])


def read(folder, years):
    days, annual, totals, elapsed, checkpoints = [], [], [], [], []
    passed = failed = False
    with (folder / 'game.log').open(errors='replace') as log:
        for line in log:
            if '[LivingWorld:det] day=' in line:
                days.append(line.split('day=', 1)[1].split()[0])
            elif '[LivingWorld:history] year=' in line:
                annual.append(line)
            elif '[LivingWorld:history] totals ' in line:
                totals.append(line)
            elif match := re.search(r'\[LivingWorld\] history: (\d+) years in (\d+) ms', line):
                elapsed.append(tuple(map(int, match.groups())))
            if '[LivingWorld:test]' in line:
                checkpoints.extend(key for key in CHECKPOINTS if '[LivingWorld:test] ' + key in line)
            passed |= '[LivingWorld:test] PASS plan=history-long ' in line
            failed |= '[LivingWorld:test] FAIL' in line
    peak = int((folder / 'VmHWM-kB').read_text())
    if (failed or not passed or tuple(checkpoints) != CHECKPOINTS
            or days != ['start', *map(str, range(years * 60))]
            or [field(row, 'year') for row in annual] != list(range(years))
            or len(totals) != 1 or len(elapsed) != 1 or elapsed[0][0] != years
            or elapsed[0][1] <= 0 or peak <= 0):
        raise ValueError(f'{folder}: failed or incomplete history or missing timing/RSS')
    rates = {k: field(totals[0], k) * 100 / years for k in TOTALS}
    rates.update({k: statistics.mean(field(row, k) for row in annual) for k in MEANS})
    return dict(rates, ms_per_year=elapsed[0][1] / years, VmHWM_kB=peak)


def compare(args):
    seen = set()

    def runs(folder, years, dll):
        def checked(seed, repeat):
            path = sample(folder, years, seed, repeat)
            record = json.loads((path / 'complete.json').read_text())
            identity = record['process']
            if not re.fullmatch(r'[0-9a-f-]{36}:\d+:\d+', identity) or identity in seen:
                raise ValueError(f'{path}: invalid or reused game process {identity}')
            seen.add(identity)
            return validate(path, record, years, seed, repeat, dll)
        return [[checked(seed, rep) for seed in SEEDS] for rep in (1, 2)]

    if args.base.resolve() == args.candidate.resolve():
        raise ValueError('expected separate baseline and candidate directories')
    baseline = build_hash(args.base, args.baseline_sha256)
    candidate = build_hash(args.candidate, args.candidate_sha256)
    if baseline == candidate:
        raise ValueError('baseline and candidate identify the same DLL')
    print(f'baseline DLL={baseline} candidate DLL={candidate}')
    failed = []
    references = {}
    for n in LENGTHS:
        ref = min(n, 500)
        # 550 reuses the already validated 500 reference, not six new samples.
        if ref not in references:
            references[ref] = runs(args.base, ref, baseline)
        base, cand = references[ref], runs(args.candidate, n, candidate)
        for key in TOTALS + MEANS:
            def averages(group):
                return [statistics.mean(row[key] for row in repeat) for repeat in group]
            lo, hi = sorted(averages(base))
            padding = max(1, hi * .25)
            bounds = max(0, lo - padding), hi + padding
            observed = averages(cand)
            print(f'{n} {key} base{ref}={lo:.4f}..{hi:.4f} allowed={bounds[0]:.4f}..{bounds[1]:.4f} candidate={observed}')
            if any(not bounds[0] <= v <= bounds[1] for v in observed):
                failed.append(f'{n} {key}')
        if n in (300, 500):
            for key in ('ms_per_year', 'VmHWM_kB'):
                old, new = (statistics.median(r[key] for repeat in g for r in repeat) for g in (base, cand))
                print(f'{n} {key} median base={old:.3f} candidate={new:.3f} ratio={new/old:.3f}')
                if new > old * 1.25:
                    failed.append(f'{n} {key}')
        if n == 500:
            maximum = max(r['VmHWM_kB'] for repeat in base for r in repeat)
            print(f'ordinary dev 550 limits 900 s and {maximum * 1.25:.0f} kB (measure separately)')
    if failed:
        raise SystemExit('FAIL ' + ', '.join(failed))
    print('PASS century ranges and paired median budgets')


if __name__ == '__main__':
    parser = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    sub = parser.add_subparsers(required=True)
    run = sub.add_parser('collect')
    run.add_argument('folder', type=Path)
    run.add_argument('years', type=int, choices=LENGTHS)
    run.add_argument('seed', choices=SEEDS)
    run.add_argument('repeat', type=int, choices=(1, 2))
    run.set_defaults(func=collect)
    check = sub.add_parser('compare')
    check.add_argument('base', type=Path)
    check.add_argument('candidate', type=Path)
    check.add_argument('--baseline-sha256')
    check.add_argument('--candidate-sha256')
    check.set_defaults(func=compare)
    args = parser.parse_args()
    try:
        args.func(args)
    except (OSError, ValueError, KeyError, TypeError, ElementTree.ParseError) as error:
        raise SystemExit(f'FAIL {error}')
