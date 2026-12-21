#!/usr/bin/env bash
# Windowed UI tour with screenshots: runs the game (Xvfb + lavapipe) with plan "uitour" and saves a PNG per UI step to
# .work/shots/. Uses the run-game.sh of ColonyScale (github.com/UrekD/ColonyScale, checked out as ../colony-scale, or
# RW_RUNNER) in windowed mode (RW_WINDOWED=1). Default game: the native Linux build in ~/RimWorld-linux (RW_GAME_DIR).
# Pacing (test-only, post-v0.4): LIVINGWORLD_TOUR_SHOT_DIR=<dir> makes the tour capture each step ITSELF — the game
# frame, once the step is ready and its view has stood still for LIVINGWORLD_TOUR_SETTLE_SECONDS (default 1 s; steps
# with camera jumps/map loads declare a longer floor) — into <dir>/NNN-<name>.png, logging "[LivingWorld:ui] shot n
# name file ms"; LIVINGWORLD_TOUR_STEP_SECONDS (default 25) is then only the settle+shot budget and a step that
# exceeds it fails loudly. Without SHOT_DIR the external xwd capture below is unchanged (every step held 25 s).
# Fast mode (RW_TOUR_FAST=1, or LIVINGWORLD_TOUR_SHOT_DIR already set): the shot dir (+ SETTLE/STEP defaults
# 1/60) is exported, the external loop is skipped, and each manifest step is verified from the game's
# "[LivingWorld:ui] shot n name file" lines plus its PNG, validated like external mode's (N10; same completeness
# and PASS/FAIL rules). The shot
# destination is resolved ONCE before setup (RW_SHOTS, else a caller-set LIVINGWORLD_TOUR_SHOT_DIR, else
# .work/shots) and used for capture, verification and listing; cleanup only removes generated shot-shaped PNGs.
set -uo pipefail
root=$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)
runner=${RW_RUNNER:-$root/../colony-scale/tools/headless/run-game.sh}
# R11: one resolved destination for capture, verification and listing — RW_SHOTS, else a caller-set
# LIVINGWORLD_TOUR_SHOT_DIR (fast mode's self-shoot target), else the default. Cleanup stays scoped to
# generated shot-shaped files (NN-name.png from the external capture, NNN-name.png from the game's self-shot).
# N10: made absolute once — a relative dir resolves against different working directories in the script and in
# the game, which makes every step show as missing.
shots=${RW_SHOTS:-${LIVINGWORLD_TOUR_SHOT_DIR:-$root/.work/shots}}
shots=$(realpath -m -- "$shots")
savedata=${RW_SAVEDATA:-$root/.work/savedata-ui}
log=${RW_LOG:-$root/.work/run/uitour.log}
mkdir -p "$shots" "$savedata/Config" "$(dirname "$log")"
rm -f "$shots"/[0-9][0-9]-*.png "$shots"/[0-9][0-9][0-9]-*.png "$log"
[[ -f $savedata/Config/ModsConfig.xml ]] || cp "$root/.work/savedata/Config/ModsConfig.xml" "$savedata/Config/" || exit 1
cat > "$savedata/Config/Prefs.xml" <<'P'
<?xml version="1.0" encoding="utf-8"?>
<PrefsData>
  <volumeMaster>0</volumeMaster>
  <screenWidth>1280</screenWidth>
  <screenHeight>720</screenHeight>
  <fullscreen>False</fullscreen>
  <customCursorEnabled>False</customCursorEnabled>
  <runInBackground>True</runInBackground>
  <langFolderName>English</langFolderName>
  <devMode>True</devMode>
</PrefsData>
P
# Fast mode: RW_TOUR_FAST=1, or the caller already set LIVINGWORLD_TOUR_SHOT_DIR -> the game self-shoots
# (Testing/UiTour.Pacing); the external xwd loop below is skipped and each manifest step is verified from the
# game's "[LivingWorld:ui] shot n name file" lines plus its PNG, validated like external mode's (N10).
# SETTLE/STEP default to 1/60 unless the caller set them.
fast=0
if [[ ${RW_TOUR_FAST:-0} == 1 || -n ${LIVINGWORLD_TOUR_SHOT_DIR:-} ]]; then fast=1; fi
if (( fast )); then
  export LIVINGWORLD_TOUR_SHOT_DIR=$shots
  export LIVINGWORLD_TOUR_SETTLE_SECONDS=${LIVINGWORLD_TOUR_SETTLE_SECONDS:-1}
  export LIVINGWORLD_TOUR_STEP_SECONDS=${LIVINGWORLD_TOUR_STEP_SECONDS:-60}
  echo "[uitour] fast mode: self-shot into $LIVINGWORLD_TOUR_SHOT_DIR (settle ${LIVINGWORLD_TOUR_SETTLE_SECONDS}s, budget ${LIVINGWORLD_TOUR_STEP_SECONDS}s/step)" >&2
fi
# Shared game slots (see tools/rw-slot.sh).
source "$root/tools/rw-slot.sh"
rw_slot_acquire
RIMWORLD_DIR=${RIMWORLD_DIR:-$("$root/tools/rimworld-dir.sh")} RW_GAME_DIR=${RW_GAME_DIR:-$HOME/RimWorld-linux} RW_WINDOWED=1 RW_RES=1280x720 \
  RW_SAVEDATA=$savedata RW_LOG=$log RW_TIMEOUT=${RW_TIMEOUT:-2100} setsid --wait "$runner" -livingworld-test=99 -livingworld-plan=uitour "$@" < /dev/null &
runner_pid=$!
fb=$(dirname "$log")/Xvfb_screen0
pending=$shots/.capture-$$.png
trap 'rm -f "$pending"' EXIT
declare -A taken=()
last_ready=
capture_at=0

latest_step() {
  grep -oE '\[LivingWorld:ui\] step [0-9]+ [a-z0-9-]+' "$log" | tail -n 1
}

valid_png() {
  python3 -I - "$1" <<'PY'
import struct
import sys
import zlib

with open(sys.argv[1], 'rb') as file:
    assert file.read(8) == b'\x89PNG\r\n\x1a\n'
    pixels = bytearray()
    seen_header = False
    while True:
        size, kind = struct.unpack('>I4s', file.read(8))
        data = file.read(size)
        assert len(data) == size and zlib.crc32(kind + data) == struct.unpack('>I', file.read(4))[0]
        if kind == b'IHDR':
            assert struct.unpack('>IIBBBBB', data) == (1280, 720, 8, 2, 0, 0, 0)
            seen_header = True
        elif kind == b'IDAT':
            pixels.extend(data)
        elif kind == b'IEND':
            assert seen_header and size == 0 and not file.read(1)
            assert len(zlib.decompress(pixels)) == 720 * (1 + 1280 * 3)
            break
PY
}

if (( fast )); then
  # Self-shot mode: the game writes the shots itself; no external capture, just wait for the tour to end.
  wait "$runner_pid" || exit "$?"
else
while kill -0 "$runner_pid" 2>/dev/null; do
  sleep 1
  [[ -f $log ]] || continue
  ready=$(grep -oE '\[LivingWorld:ui\] ready [0-9]+ [a-z0-9-]+' "$log" | tail -n 1)
  [[ -n $ready && $(latest_step) == "${ready/ ready / step }" ]] || continue
  read -r _ _ n name <<< "$ready"
  key=$n:$name
  [[ ! ${taken[$key]+captured} ]] || continue
  if [[ $ready != "$last_ready" ]]; then
    last_ready=$ready
    capture_at=$((SECONDS + 14))  # allow the repaint to reach the framebuffer and camera moves to finish
  fi
  if (( SECONDS >= capture_at )) && python3 "$(dirname "$runner")/xwd2png.py" "$fb" "$pending" 2>/dev/null \
      && valid_png "$pending" 2>/dev/null && [[ $(latest_step) == "${ready/ ready / step }" ]] \
      && mv -f "$pending" "$shots/$(printf %02d "$n")-$name.png"; then
    taken[$key]=1
    echo "[uitour] shot $n $name" >&2
  fi
done
wait "$runner_pid" || exit "$?"
fi
manifest=$(sed -n 's/^.*\[LivingWorld:ui\] manifest //p' "$log")
if [[ -z $manifest ]] || ! grep -qF '[LivingWorld:ui] done' "$log" \
    || ! grep -qF '[LivingWorld:test] PASS plan=uitour' "$log" || grep -qF '[LivingWorld:test] FAIL' "$log"; then
  echo "[uitour] tour failed or did not report its manifest and completion" >&2
  exit 1
fi
missing=0
if (( fast )); then
  declare -A shotSeen=()
  while read -r _ _ n name; do shotSeen[$n:$name]=1; done < <(grep -oE '\[LivingWorld:ui\] shot [0-9]+ [a-z0-9-]+' "$log")
fi
read -r -a expected <<< "$manifest"
for key in "${expected[@]}"; do
  n=${key%%:*}
  name=${key#*:}
  if (( fast )); then
    if [[ -z ${shotSeen[$key]+x} ]] || ! valid_png "$shots/$(printf %03d "$n")-$name.png" 2>/dev/null; then
      echo "[uitour] missing self-shot or valid PNG for $n $name" >&2
      missing=1
    fi
  elif [[ ! ${taken[$key]+captured} || ! -s $shots/$(printf %02d "$n")-$name.png ]]; then
    echo "[uitour] missing repaint or valid PNG for $n $name" >&2
    missing=1
  fi
done
(( missing == 0 )) || exit 1
ls "$shots"
