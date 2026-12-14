#!/usr/bin/env python3
"""Quiet release gate. Run from the candidate checkout with RW_GAME_DIR set to a private Linux copy."""

import json
import os
from pathlib import Path
import re
import shutil
import signal
import subprocess
import tempfile
import xml.etree.ElementTree as ET

ROOT = Path(__file__).resolve().parents[1]
BASE = "d6aa7f5b079cc0b9e56a0b42ac991d41993261e7"  # pre-feature Mods tree
MOD = Path("Mods/LivingWorld")
SEEDS = (1, 2, 3)
ACCEPT = "banditsaccept"
LAUNCH = re.compile(r"\[camps\] .+ band of (\d+) leaves (.+) for tile (\d+) \((near|far)(, pity)?\)$")
TIMING = re.compile(r"daily step over budget on \d+ days \(worst [\d.]+ ms, budget 40\)"
                    r"|(?:daily|ambush) p95=[\d.]+ max=[\d.]+ ms over budget")


def require(ok, why):
    if not ok:
        raise ValueError(why)


def one(pattern, log):
    matches = re.findall(pattern, log, re.MULTILINE)
    require(len(matches) == 1, f"expected one {pattern}, got {len(matches)}")
    return matches[0]


def evidence(log, plan, seed):
    start = int(one(r"\[LivingWorld:test\] start: tick (\d+),", log))
    reload_tick = int(one(r"\[LivingWorld:test\] after reload: tick=(\d+)", log))
    require(reload_tick == start + 900000, "wrong reload tick")
    launches, timers = [], []
    day = samples = pity = near = world = 0
    markers = []
    # The header at D and its cumulative sample precede the step at D. The last
    # interval has no next header, so check against the end-of-run totals too.
    for line in log.splitlines():
        if m := re.search(r"\[LivingWorld:metrics\] day=(\d+) ", line):
            day += 1
            require(int(m[1]) == day and samples == day - 1, f"missing header or sample at {day}")
        elif m := re.search(r"\[LivingWorld:metrics\] camps live=\d+ near=(\d+) bands=(\d+) spawned=(\d+) pity=(\d+)", line):
            samples += 1
            require(day == samples and (int(m[3]), int(m[4])) == (len(launches), pity), f"counters at {day}")
            near, world = max(near, int(m[1])), max(world, int(m[2]))
        elif m := LAUNCH.search(line):
            require(samples == day and day >= 3 and (not launches or day > launches[-1][0]), f"ambiguous launch at {day}")
            launches.append((day, m[2], int(m[1]), int(m[3]), m[4], bool(m[5])))
            pity += bool(m[5])
        elif m := re.search(r"\[camps\] daily step ([\d.]+) ms", line):
            timers.append((day, float(m[1])))
        elif m := re.search(r"\[LivingWorld:test\] (saving at day \d+|reloaded save)", line):
            markers.append((day, m[1]))
    require(day == samples == 30 and markers == [(15, "saving at day 15"), (15, "reloaded save")], "days or reload")

    if plan == ACCEPT:
        summary = one(rf"\[LivingWorld:camps\] acceptance seed={seed}: pirate towns within 40 tiles of the colony=(\d+), "
                      r"first near camp day=(-?\d+), pity at first=-?\d+, spawned=(\d+), pity camps=(\d+), "
                      r"max near=(\d+), max world=(\d+), .*traffic=Busy visitors=True, samples=30$", log)
    else:
        summary = one(r"\[LivingWorld:settings\] towns=(\d+) first-near=(-?\d+) spawned=(\d+) pity=(\d+) "
                      r"daily=30/\((\d+), (\d+)\) .*beforeReload=15$", log)
    towns, first, spawned, total_pity, peak_near, peak_world = map(int, summary)
    require((spawned, total_pity, peak_near, peak_world) == (len(launches), pity, near, world), "final totals or peaks")
    result = dict(seed=seed, days=day, towns=towns, first_near=first, spawned=spawned, rate=spawned/day,
                  pity=pity, peaks=(near, world), launches=launches)
    report = dict(result, start=start, reload=reload_tick, above_5ms=timers)
    if plan == ACCEPT:
        require(towns > 0 and first >= 0, "missing nearby sources or first standing camp")
    else:
        factor = int(plan[-2])
        for phase in ("begin", "reload"):
            one(rf"\[LivingWorld:settings\] {phase} requested={factor} effective={factor}$", log)
        steps = re.findall(r"\[LivingWorld:settings\] day=(\d+) step=([\d.]+) launch=(True|False)", log)
        require([int(d) for d, _, _ in steps] == list(range(1, 31)), "missing camp steps")
        require([int(d) for d, _, hit in steps if hit == "True"] == [x[0] for x in launches], "launch days")
        times = [float(ms) for _, ms, _ in steps]
        require(all(1 <= d <= 30 and ms <= times[d - 1] + .051 for d, ms in timers), "camp timer mismatch")
        times.sort()
        p95, peak = map(float, one(r"\[LivingWorld:settings\] daily n=30 median=[\d.]+ p95=([\d.]+) max=([\d.]+)", log))
        require((p95, peak) == (times[28], times[29]), "daily timing mismatch")
        report.update(p95=p95, max_ms=peak, camp_budget=p95 <= 10 and peak <= 40)
    return result, report


def run(out, env, profile, tag, plan, seed):
    for attempt in (1, 2):
        folder = out / f"{tag}-{seed}-{attempt}"
        data = folder / "savedata"
        (data / "Config").mkdir(parents=True)
        shutil.copyfile(profile, data / "Config/ModsConfig.xml")
        log = folder / "game.log"
        link = Path(env["RW_GAME_DIR"]) / MOD
        target = link.resolve()
        require((target == ROOT / MOD) == (tag not in ("base", "repeat")), "wrong mod selected")
        load = os.getloadavg()
        print(folder.name, plan, load, flush=True)
        with (folder / "runner.txt").open("w") as stream:
            rc = subprocess.run(["tools/autotest.sh", "30", plan], cwd=ROOT, stdout=stream, stderr=subprocess.STDOUT,
                                env=dict(env, RW_SAVEDATA=str(data), RW_LOG=str(log), LIVINGWORLD_SEED=str(seed))).returncode
        require(link.resolve() == target, "mod changed during run")
        try:
            raw = log.read_text()
            verdict = one(r"\[LivingWorld:test\] ((?:PASS|FAIL) plan=.*)$", raw)
            if rc:
                print(verdict, flush=True)
            result, report = evidence(raw, plan, seed)
            report.update(load=load, end_load=os.getloadavg(), verdict=verdict, exit=rc)
            print(json.dumps(report), flush=True)
            (folder / "result.json").write_text(json.dumps(report, indent=2) + "\n")
            if rc == 0 and verdict.startswith(f"PASS plan={plan} days=30 errors=0 "):
                require(report.get("camp_budget", True), "budget breach despite PASS")
                return result
            problems = verdict.partition(" PROBLEMS: ")[2].split("; ")
            if not (rc == 1 and verdict.startswith(f"FAIL plan={plan} days=30 errors=0 ")
                    and all(TIMING.fullmatch(problem) for problem in problems)):
                return None
        except (OSError, ValueError) as error:
            print(folder.name, "incomplete evidence:", error, flush=True)
            return None
    return None


def main():
    os.chdir(ROOT)
    main_root = Path(subprocess.check_output(["git", "rev-parse", "--git-common-dir"], text=True).strip()).resolve().parent
    profile = main_root / ".work/savedata/Config/ModsConfig.xml"
    mods = [node.text for node in ET.parse(profile).findall("./activeMods/li")]
    dlcs = ["ludeon.rimworld." + name for name in ("royalty", "ideology", "biotech", "anomaly", "odyssey")]
    require(mods == ["brrainz.harmony", "ludeon.rimworld", *dlcs, "urekd.livingworld"], "need all-DLC profile")
    game = Path(os.environ["RW_GAME_DIR"]).resolve()
    link = game / MOD
    require(game != (Path.home() / "RimWorld-linux").resolve() and (game / "RimWorld").is_file()
            and link.is_symlink() and link.resolve() == ROOT / MOD, "link a private native installation to this checkout first")
    env = {k: v for k, v in os.environ.items() if not k.startswith("LIVINGWORLD_")}
    env.update(RW_GAME_DIR=str(game), RW_WINDOWED="0", LIVINGWORLD_TRAFFIC="busy", LIVINGWORLD_NPCVISITORS="1")
    env.setdefault("RW_RUNNER", str(main_root.parent / "colony-scale/tools/headless/run-game.sh"))
    env.setdefault("RW_SLOTS", "2")
    require(Path(env["RW_RUNNER"]).is_file(), "missing ColonyScale runner")
    output = ROOT / ".work/run"
    output.mkdir(parents=True, exist_ok=True)
    out = Path(tempfile.mkdtemp(prefix="settings-live-", dir=output))
    revision = subprocess.check_output(["git", "rev-parse", "HEAD"], text=True).strip()
    if subprocess.run(["git", "diff", "--quiet", "HEAD", "--", MOD]).returncode:
        revision += "+modified"
    build = (game / "Version.txt").read_text().strip()
    print(out, build, revision, flush=True)
    (out / "versions.txt").write_text(f"{build}\nbase {BASE}\ncandidate {revision}\n")
    maximum = one(r"const float BanditCampFrequencyMax = ([23])f;", (MOD / "Source/LivingWorld/Core/LivingWorldMod.cs").read_text())
    subprocess.run(["make", "build"], check=True)
    with tempfile.TemporaryDirectory(dir=out) as tmp:
        base = Path(tmp)
        with tempfile.TemporaryFile() as archive:
            subprocess.run(["git", "archive", BASE, MOD, "Makefile", "tools/rimworld-dir.sh"], stdout=archive, check=True)
            archive.seek(0)
            subprocess.run(["tar", "-xf", "-"], cwd=base, stdin=archive, check=True)
        subprocess.run(["make", "build"], cwd=base, check=True)
        original = link.readlink()

        def select(target):
            temp = link.with_name(f".settings-{os.getpid()}")
            temp.symlink_to(target)
            temp.replace(link)

        try:
            select(base / MOD)
            baseline = {s: run(out, env, profile, "base", ACCEPT, s) for s in SEEDS}
            select(original)
            parity = all(baseline.values())
            if parity:
                for seed in SEEDS:
                    candidate = run(out, env, profile, "candidate", ACCEPT, seed)
                    if candidate != baseline[seed]:
                        parity = False
                        if candidate:
                            select(base / MOD)
                            repeat = run(out, env, profile, "repeat", ACCEPT, seed)
                            select(original)
                            print(seed, "baseline unstable or failed" if repeat != baseline[seed] else "candidate differs")
            else:
                print("Parity blocked by baseline. Skipping candidate comparisons.")
            high = run(out, env, profile, "maximum", f"settings{maximum}x", 1)
            zero = run(out, env, profile, "zero", "settings0x", 1)
        finally:
            select(original)
    passed = bool(parity and high and zero)
    print("PASS" if passed else "FAIL", f"parity={parity} {maximum}x={bool(high)} 0x={bool(zero)}", out)
    return 0 if passed else 1


if __name__ == "__main__":
    signal.signal(signal.SIGTERM, signal.default_int_handler)
    raise SystemExit(main())
