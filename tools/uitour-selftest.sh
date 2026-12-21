#!/usr/bin/env bash
# Self-test of tools/uitour.sh fast mode without a game (N10, r2-opus): a fake runner stands in for the game and
# proves the two fast-mode findings red/green locally. (1) A relative RW_SHOTS must resolve to ONE absolute
# destination: the script and the game read LIVINGWORLD_TOUR_SHOT_DIR from different working directories, so a
# relative dir makes every step show as missing. (2) Fast mode must validate the shot PNGs like external mode: a
# non-PNG file with bytes must fail, not pass on size alone. Sandbox: a copy of uitour.sh with a stubbed rw-slot.sh
# (no game slot is taken), a dummy ModsConfig, and a runner that writes the tour log lines and self-shoots the
# manifest steps into the shot dir it was given, resolved from its own working directory (like the game).
set -uo pipefail
root=$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)
script=${UITOUR_SH:-$root/tools/uitour.sh}
mkdir -p "$root/.work/tmp"; sandbox=$(mktemp -d "$root/.work/tmp/uitour-selftest.XXXXXX") || exit 2
trap 'rm -rf "$sandbox"' EXIT
mkdir -p "$sandbox/tools" "$sandbox/.work/savedata/Config" "$sandbox/.work/run" "$sandbox/caller" "$sandbox/game"
cp "$script" "$sandbox/tools/uitour.sh"
printf '#!/usr/bin/env bash\nrw_slot_acquire() { :; }\n' > "$sandbox/tools/rw-slot.sh"
touch "$sandbox/.work/savedata/Config/ModsConfig.xml"
cat > "$sandbox/runner" <<'EOF'
#!/usr/bin/env bash
# Stands in for the game: writes the tour's log lines (the manifest and shot lines carry the unpadded step index,
# the shot files the D3-padded one, as UiTour.cs:233 and UiTour.Pacing.cs:143/157 do), then self-shoots the
# manifest steps into the shot dir the script exported, resolved from this (the game-side) working directory.
# SHOT_MODE=garbage writes bytes that are no PNG for the first shot.
cd "$FAKE_GAME_CWD" || exit 2
dir=$LIVINGWORLD_TOUR_SHOT_DIR
mkdir -p "$dir" || exit 2
png() { # dest, mode
  if [[ $2 == garbage ]]; then head -c 4096 /dev/urandom > "$1"; return; fi
  python3 - "$1" <<'PY'
import struct, sys, zlib
w, h = 1280, 720
raw = b''.join(b'\x00' + b'\x10\x20\x30' * w for _ in range(h))
def chunk(kind, data):
    return struct.pack('>I', len(data)) + kind + data + struct.pack('>I', zlib.crc32(kind + data) & 0xffffffff)
with open(sys.argv[1], 'wb') as f:
    f.write(b'\x89PNG\r\n\x1a\n')
    f.write(chunk(b'IHDR', struct.pack('>IIBBBBB', w, h, 8, 2, 0, 0, 0)))
    f.write(chunk(b'IDAT', zlib.compress(raw)))
    f.write(chunk(b'IEND', b''))
PY
}
{
  echo "[LivingWorld:ui] manifest 0:alpha 1:beta"
  echo "[LivingWorld:ui] shot 0 alpha"
  echo "[LivingWorld:ui] shot 1 beta"
  echo "[LivingWorld:test] PASS plan=uitour"
  echo "[LivingWorld:ui] done"
} > "$RW_LOG"
png "$dir/000-alpha.png" "${SHOT_MODE:-valid}"
png "$dir/001-beta.png" valid
EOF
chmod +x "$sandbox/runner"
status=0
run_fast() { # name, expected rc, expected message pattern, shots arg, SHOT_MODE
  local name=$1 want_rc=$2 want=$3 shots=$4 mode=$5 out rc
  out=$(cd "$sandbox/caller" && RW_TOUR_FAST=1 RW_SHOTS=$shots SHOT_MODE=$mode \
    RW_RUNNER="$sandbox/runner" FAKE_GAME_CWD="$sandbox/game" \
    RW_SAVEDATA="$sandbox/.work/savedata" RW_LOG="$sandbox/.work/run/uitour.log" \
    RIMWORLD_DIR="$sandbox" RW_GAME_DIR="$sandbox" \
    bash "$sandbox/tools/uitour.sh" 2>&1); rc=$?
  if (( rc == want_rc )) && grep -qF "$want" <<< "$out"; then
    echo "ok   $name (exit $rc)"
  else
    echo "FAIL $name: exit $rc (want $want_rc), looking for /$want/, got: $out"
    status=1
  fi
}
# N10a: a relative RW_SHOTS resolves against the caller's directory here and the game's elsewhere — it must be
# made absolute once, so the game's self-shots land where the script verifies them.
run_fast "relative shot dir resolves once" 0 "" relshots valid
# N10b: fast mode validates the PNGs like external mode — bytes that are no PNG must fail the step.
run_fast "garbage PNG fails validation" 1 "missing self-shot or valid PNG" "$sandbox/shots-garbage" garbage
# A good absolute-dir run stays green (the validation is not over-strict).
run_fast "valid run passes" 0 "" "$sandbox/shots-good" valid
exit $status