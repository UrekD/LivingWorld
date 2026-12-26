#!/usr/bin/env bash
# Equivalence of the synchronous and the chunked world-history paths: same seed/world, one autotest run per phase
# (LW_CHUNK_PHASE=sync vs the default chunked), compared byte for byte on the chronicle digest logged by
# Testing/HistoryChunkChecks ([LivingWorld:chunk] ... digest=<hex>) and on every per-day [LivingWorld:det] line
# (LIVINGWORLD_DETERMINISM=1 is set for both runs, so the day lines carry the world-state hashes too).
# Usage: tools/history-chunk-equivalence.sh [years]   (history years for both runs; default 100 = NormalHistoryYears)
# Env: RW_SAVEDATA (PARENT folder for this script's scratch; default .work/savedata-chunk), RW_LOG dir is .work/run.
#      RW_KEEP=1 leaves the scratch child behind instead of deleting it (it is never reused: every run gets its own).
# Exit: 0 equivalent, 1 not equivalent, 2 a run failed to finish or an input/check was not satisfied.
#
# Scratch (review 01): the caller's RW_SAVEDATA is only ever a PARENT. This script creates one uniquely named child
# inside it, validates every input before creating anything, and deletes only that child - never the parent, never a
# sibling. A shared profile therefore cannot lose a save to a retry here.
# Completion (review 29): every run writes its own freshly named log, and a run counts as finished only when that log
# carries the digest line of ITS OWN phase and path. Before comparing, the script verifies that both runs started from
# the same world (non-empty, equal fingerprints), ran the requested number of years, and logged one contiguous day
# per history day - two empty streams must not compare equal.
set -uo pipefail
root=$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)
years=${1:-100}
[[ $years =~ ^[1-9][0-9]*$ ]] || { echo "[chunk-equiv] years must be a positive integer, got '$years'"; exit 2; }
daysPerYear=60 # Verse.GenDate.DaysPerYear: the day count a run must have logged for the requested years
wantDays=$((years * daysPerYear))

# ---- inputs first: nothing is created or deleted until every input is known good (review 01) ----
common=$(git -C "$root" rev-parse --git-common-dir 2>/dev/null) || common=
[[ -n $common ]] && { [[ $common == /* ]] || common=$root/$common; main=${common%/.git}; }
main=${main:-}
src=$root/.work/savedata/Config/ModsConfig.xml
if [[ ! -f $src && -n $main && -f $main/.work/savedata/Config/ModsConfig.xml ]]; then src=$main/.work/savedata/Config/ModsConfig.xml; fi
[[ -f $src ]] || { echo "[chunk-equiv] no ModsConfig.xml to copy"; exit 2; }
runner=${RW_RUNNER:-$root/../colony-scale/tools/headless/run-game.sh}
if [[ ! -x $runner && -n $main ]]; then
  runner=$main/../colony-scale/tools/headless/run-game.sh
  [[ -x $runner ]] || { echo "[chunk-equiv] no run-game.sh at $runner"; exit 2; }
fi
[[ -x $root/tools/autotest.sh ]] || { echo "[chunk-equiv] no tools/autotest.sh"; exit 2; }

# ---- our own scratch child of the caller's folder (review 01) ----
parent=${RW_SAVEDATA:-$root/.work/savedata-chunk}
mkdir -p "$parent" || { echo "[chunk-equiv] cannot create the scratch parent $parent"; exit 2; }
[[ -d $parent ]] || { echo "[chunk-equiv] $parent is not a directory"; exit 2; }
tag="chunk-equiv-$$-$(date +%s)"
savedata=$parent/$tag
mkdir -p "$savedata/Config" || { echo "[chunk-equiv] cannot create $savedata"; exit 2; }
cleanup() { [[ -n ${RW_KEEP:-} ]] || rm -rf "$savedata"; }
trap cleanup EXIT
mkdir -p "$root/.work/run"
cp "$src" "$savedata/Config/ModsConfig.xml"
export RW_RUNNER=$runner
# The same settings for both runs: identical history length; the ONLY difference between the runs is LW_CHUNK_PHASE.
write_settings() {
  cat > "$savedata/Config/Mod_LivingWorld_LivingWorldMod.xml" <<EOF
<?xml version="1.0" encoding="utf-8"?>
<SettingsBlock>
	<ModSettings Class="LivingWorld.LivingWorldSettings">
		<historyYears>$years</historyYears>
	</ModSettings>
</SettingsBlock>
EOF
}
write_settings
export LIVINGWORLD_DETERMINISM=1
# World start is frame-driven enough that a busy host can hand the two runs different worlds before history begins
# (seen: nextHediffID 60 vs 66 under load). The fingerprint check below turns that into an actionable exit 2 instead
# of a misleading digest mismatch; warn before starting so a known-busy host is not walked into.
io10=$(awk '/^some/{split($2,a,"="); print a[2]}' /proc/pressure/io 2>/dev/null | cut -d. -f1)
if [[ -n ${io10:-} && $io10 -ge 5 && -z ${RW_ALLOW_BUSY:-} ]]; then
  echo "[chunk-equiv] WARNING: io pressure avg10=$io10% (>=5) - world start may become frame-load dependent; wait for a quiet host or set RW_ALLOW_BUSY=1"
fi
log_sync=$root/.work/run/chunk-sync-$tag.log
log_chunked=$root/.work/run/chunk-chunked-$tag.log

run_phase() { # $1 = phase name, $2 = log. A run finishes only when ITS OWN fresh log carries its own phase's digest.
  local phase=$1 log=$2 attempt
  for attempt in 1 2; do
    rm -f "$log" # a stale log from an earlier run must never qualify this one (review 29)
    if [[ $attempt == 2 ]]; then
      # Fix round 2 N7: the retry starts from a fresh child - the old wipe existed to drop the partial TextureCache
      # spin a half-finished run can leave, and reusing the unwiped child brought it back.
      rm -rf "$savedata"
      mkdir -p "$savedata/Config" || { echo "[chunk-equiv] cannot recreate $savedata"; return 1; }
      cp "$src" "$savedata/Config/ModsConfig.xml"
      write_settings
    fi
    RW_TIMEOUT=${RW_EQUIV_TIMEOUT:-900} RW_LOG=$log RW_SAVEDATA=$savedata LW_CHUNK_PHASE=$phase \
      "$root/tools/autotest.sh" 3 normal > /dev/null
    if grep -aoE "\[LivingWorld:chunk\] phase=$phase path=$phase digest=[0-9a-f]+ entries=[1-9][0-9]*" "$log" 2>/dev/null | head -1 | grep -q .; then
      return 0
    fi
    [[ $attempt == 1 ]] || break
    echo "[chunk-equiv] $phase run produced no $phase digest line; retrying once on the same scratch child..."
  done
  echo "[chunk-equiv] $phase run did not finish: $log"
  return 1
}
echo "[chunk-equiv] sync run ($years years)..."
run_phase sync "$log_sync" || exit 2
echo "[chunk-equiv] chunked run ($years years)..."
run_phase chunked "$log_chunked" || exit 2

# Start-state fingerprint: the pre-history state hashes must match AND be present, or the two runs did not begin from
# the same world and any digest difference is meaningless (exit 2, not 1). The id counters may differ: vanilla's map
# generation makes other things in every process, and history must not depend on them (Story/HistoryPeople.cs).
finger() { grep -aE '\[LivingWorld:det\] day=start' "$1" | sed -E 's/^[0-9:.]+ +//'; }
ids() { grep -aE '\[LivingWorld:detids\]' "$1" | sed -E 's/^[0-9:.]+ +//'; }
fs=$(finger "$log_sync"); fc=$(finger "$log_chunked")
[[ -n $fs ]] || { echo "[chunk-equiv] sync log has no start fingerprint ($log_sync)"; exit 2; }
[[ -n $fc ]] || { echo "[chunk-equiv] chunked log has no start fingerprint ($log_chunked)"; exit 2; }
if [[ $fs != "$fc" ]]; then
  echo "[chunk-equiv] START-STATE DIFFERS (worlds not identical before history - host load made world start frame-dependent?)"
  diff <(printf '%s\n' "$fs") <(printf '%s\n' "$fc") | head -6 | cut -c1-200
  exit 2
fi
if [[ $(ids "$log_sync") != "$(ids "$log_chunked")" ]]; then
  echo "[chunk-equiv] note: other people or things were made before history in the two runs; the histories must still agree"
  diff <(ids "$log_sync") <(ids "$log_chunked") | cut -c1-200
fi
# Per-day det lines carry the same wall-clock-free payload as the fingerprint, but the log prefix is a timestamp: the sync
# run emits all day lines in one frame while the chunked pump spreads them over seconds, so the prefix must be stripped
# before comparing or two byte-identical histories would still "differ".
det() { grep -a '\[LivingWorld:det\]' "$1" | sed -E 's/^[0-9:.]+ +//'; }
# Every history day logged exactly once, 0..wantDays-1, in both runs (review 29: a truncated or duplicated day stream
# must not compare equal to the same truncation in the other run; fix round 2 N7: the raw count is compared before the
# dedup, so duplicate day lines fail here instead of collapsing through uniq).
days_ok() {
  local got raw n
  raw=$(grep -ao '\[LivingWorld:det\] day=[0-9]\+' "$1" | wc -l)
  [[ $raw -eq $wantDays ]] || return 1
  got=$(grep -ao '\[LivingWorld:det\] day=[0-9]\+' "$1" | sed 's/.*day=//' | sort -n | uniq)
  n=$(printf '%s\n' "$got" | grep -c .)
  [[ $n -eq $wantDays ]] || return 1
  [[ $(printf '%s\n' "$got" | head -1) -eq 0 ]] || return 1
  [[ $(printf '%s\n' "$got" | tail -1) -eq $((wantDays - 1)) ]] || return 1
}
days_ok "$log_sync" || { echo "[chunk-equiv] sync log did not log $wantDays contiguous history days (got $(grep -aoc '\[LivingWorld:det\] day=[0-9]\+' "$log_sync"))"; exit 2; }
days_ok "$log_chunked" || { echo "[chunk-equiv] chunked log did not log $wantDays contiguous history days"; exit 2; }
# The requested length really ran (Tail logs the clamped years).
grep -aq "history: $years years" "$log_sync" || { echo "[chunk-equiv] sync log does not report a $years-year history"; exit 2; }
grep -aq "history: $years years" "$log_chunked" || { echo "[chunk-equiv] chunked log does not report a $years-year history"; exit 2; }

ls_=$(grep -aoE 'phase=[a-z]+ path=[a-z]+ digest=[0-9a-f]+ entries=[0-9]+' "$log_sync" | head -1)
lc=$(grep -aoE 'phase=[a-z]+ path=[a-z]+ digest=[0-9a-f]+ entries=[0-9]+' "$log_chunked" | head -1)
[[ -n $ls_ && -n $lc ]] || { echo "[chunk-equiv] missing digest line (sync: '$ls_' chunked: '$lc')"; exit 2; }
ds=${ls_#*digest=}; ds=${ds%% *}
dc=${lc#*digest=}; dc=${dc%% *}
ps=${ls_#*path=}; ps=${ps%% *}
pc=${lc#*path=}; pc=${pc%% *}
[[ $ps == sync ]] || { echo "[chunk-equiv] sync log took the $ps path"; exit 2; }
[[ $pc == chunked ]] || { echo "[chunk-equiv] chunked log took the $pc path"; exit 2; }
if [[ $ds != "$dc" ]]; then
  echo "[chunk-equiv] DIGEST MISMATCH: sync $ls_ vs chunked $lc"; exit 1
fi
state() { grep -aoE '\[LivingWorld:chunk\] .* state=[0-9a-f]+' "$1" | head -1 | sed 's/.* state=//'; }
ss=$(state "$log_sync"); sc=$(state "$log_chunked")
[[ -n $ss && -n $sc ]] || { echo "[chunk-equiv] missing state digest (sync: '$ss' chunked: '$sc')"; exit 2; }
[[ $ss == "$sc" ]] || { echo "[chunk-equiv] STATE MISMATCH: sync $ss vs chunked $sc"; exit 1; }
if ! diff <(det "$log_sync") <(det "$log_chunked") > /dev/null; then
  echo "[chunk-equiv] per-day determinism lines differ:"
  diff <(det "$log_sync") <(det "$log_chunked") | head -20
  exit 1
fi
echo "[chunk-equiv] PASS: $years-year histories identical (digest $ds, $(det "$log_sync" | wc -l) det lines)"
