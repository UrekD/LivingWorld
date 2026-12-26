#!/usr/bin/env bash
# Inert proof for history: runs the `history` plan (1 day after the 10 generated years; another plan with the plan argument, e.g. history-long: 300 years) through tools/autotest.sh and keeps the
# [LivingWorld:history] lines with the log timestamp prefix and every wall-clock token (ms=<number> or <name>Ms=<number>, e.g. dailyMs=; not items=, farms=) stripped. The same seed
# and the same build must give the same lines, so a feature that is off (or whose DLC is absent) must reproduce the golden exactly.
# Every run sets LIVINGWORLD_DETERMINISM=1, so the game also logs one [LivingWorld:det] line per history day (a checksum of the sim
# state, Verse.Rand's seed and draws so far); they are kept with the history lines, so the first differing line names the first differing day.
# The one [LivingWorld:detids] line (id counters, leaders' thing ids) is logged but not compared.
# Usage: tools/history-golden.sh determinism <suffix>           two runs on one build and folder; the lines must be identical
#                                                               (the day lines, and the digest of the finished history: [LivingWorld:chunk] digest= and state=);
#                                                               determinism "" "" history-twice: two worlds of the seed in each of the two processes
#        tools/history-golden.sh record <suffix> [off,list]     write the golden <main checkout>/.work/golden/baseline-history<suffix>.txt (from the main checkout only;
#                                                               from another worktree GOLDEN_DIR must name a folder of your own; the header records plan, days and years)
#                                                               (with an off list: baseline-history<suffix>@off-<list>.txt, run with those settings off)
#        tools/history-golden.sh compare <suffix> [off,list]    run (with LIVINGWORLD_SETTINGS_OFF=off,list) and diff against the golden
#                                                               (the @off-<list> golden when one was recorded, else the plain one)
# Every command takes the plan as an optional last argument (default history; with it the golden is baseline-<plan><suffix>.txt, the file of the plan
# history keeps its name), for determinism and compare also as GOLDEN_PLAN; determinism needs an empty off list then:  determinism "" "" history-long.
# GOLDEN_YEARS=<n> runs the history plans for n years instead of their own length (LIVINGWORLD_HISTORY_YEARS; a golden is only comparable with the same value).
# GOLDEN_INERT=1 runs with LIVINGWORLD_P1_INERT=1 (deep history P1 off: the build must then reproduce the golden recorded before P1; never record with it).
# <suffix> is the save-data folder: "" (.work/savedata, all DLCs), -nodlc, -ideo, -bio, -roy, -ano, -ideobio (tools/make-savedata.sh).
# The folder is looked up in this checkout's .work, then in the main checkout's; only its ModsConfig.xml is used (each run gets a scratch
# folder .work/savedata-golden<suffix>-<tag>, so saves of other runs are untouched).
# The golden lives in the main checkout (found through git's common dir), so every worktree sees the same files. The merge rule
# (specs/dlc.md, Tests): regenerate a golden only in the merge of a step that intends to change history on that folder.
# Env: RW_GAME_DIR (default ~/RimWorld-linux: the native build of tools/regression.sh), RW_TIMEOUT (default 900 s per game),
#      RW_DAYS (days after history, default 1; a golden is only comparable with the same value), GOLDEN_DIR (override the golden folder).
#      The game loads the Mods/LivingWorld that <RW_GAME_DIR>/Mods links to: make that this checkout (tools/link-mod.sh) before running.
# Exit: 0 clean, 1 lines differ or a game failed, 2 usage or missing input.
set -uo pipefail
root=$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)
cd "$root"
G=${RW_GAME_DIR:-$HOME/RimWorld-linux}
days=${RW_DAYS:-1}

common=$(git rev-parse --git-common-dir 2>/dev/null) || common=.git
[[ $common == /* ]] || common=$root/$common
main=$(cd "$common/.." && pwd)
golden_dir=${GOLDEN_DIR:-$main/.work/golden}

usage() { sed -n '2,/^set -uo/p' "${BASH_SOURCE[0]}" | grep '^#' | sed 's/^# \{0,1\}//' >&2; exit 2; }
[[ $# -ge 2 ]] || usage
cmd=$1 suffix=$2 off=${3:-} plan=${4:-${GOLDEN_PLAN:-history}}
[[ $plan =~ ^[a-z][a-z0-9-]*$ ]] || { echo "plan must be lower case letters, digits and -, got '$plan'" >&2; exit 2; }
planname=$plan
[[ $cmd != record || -n ${GOLDEN_DIR:-} || $root == "$main" ]] || { echo "record writes into the main checkout's golden folder: run it there, or set GOLDEN_DIR to a folder of your own" >&2; exit 2; }
[[ $cmd != record || -z ${GOLDEN_INERT:-} ]] || { echo "never record a golden with GOLDEN_INERT" >&2; exit 2; }
[[ $suffix =~ ^(-[a-z0-9]+)?$ ]] || { echo "suffix must be empty or -name (lower case), got '$suffix'" >&2; exit 2; }
[[ $cmd != determinism || -z $off ]] || usage
case $cmd in determinism | record | compare) ;; *) usage ;; esac
golden=$golden_dir/baseline-$planname$suffix.txt
# A golden recorded with settings off (e.g. the inert proof of a feature whose plain golden was recorded with it on).
[[ -z $off ]] || off_golden=$golden_dir/baseline-$planname$suffix@off-${off//,/+}.txt
[[ $cmd == record && -n $off ]] && golden=$off_golden
[[ $cmd == compare && -n $off && -f $off_golden ]] && golden=$off_golden
label=${suffix:-"(all DLCs)"}

config=
for d in "$root/.work" "$main/.work"; do
  [[ -f $d/savedata$suffix/Config/ModsConfig.xml ]] && { config=$d/savedata$suffix/Config/ModsConfig.xml; break; }
done
[[ -n $config ]] || { echo "no .work/savedata$suffix/Config/ModsConfig.xml (tools/make-savedata.sh '$suffix' ...)" >&2; exit 2; }
[[ -d $G ]] || { echo "game dir $G not found (RW_GAME_DIR)" >&2; exit 2; }
mkdir -p .work/run
# The last history year a complete run logs, and the game's time limit: the plan's own length (10 years, history-twice 50, history-long 300), unless GOLDEN_YEARS says another.
case $plan in
  history) lastyear=9 timeout=900 ;;
  history-long) lastyear=299 timeout=3600 ;;
  history-twice) lastyear=49 timeout=1800 ;;
  *) lastyear=9 timeout=900 ;;
esac
defyears=$((lastyear + 1))
[[ $cmd != record || -z ${GOLDEN_YEARS:-} || $GOLDEN_YEARS == "$defyears" ]] || { echo "record with GOLDEN_YEARS=$GOLDEN_YEARS would replace the $plan golden of $defyears years: a golden is only comparable with its own length" >&2; exit 2; }
[[ -z ${GOLDEN_YEARS:-} ]] || { lastyear=$((GOLDEN_YEARS - 1)); (( GOLDEN_YEARS > 100 )) && timeout=3600; }

# run <tag> <settings-off-or-empty> <out-file>: one game; the stripped history lines go to <out-file>. Returns 1 when the game or the extraction fails.
run() {
  local tag=$1 so=$2 out=$3
  local sd=$PWD/.work/savedata-golden$suffix-$tag log=$PWD/.work/run/golden$suffix-$tag.log inert=""
  [[ -z ${GOLDEN_INERT:-} ]] || inert=1
  rm -rf "$sd"
  mkdir -p "$sd/Config"
  cp "$config" "$sd/Config/ModsConfig.xml"
  rm -f "$log"
  echo "[history-golden] $label $tag: game $G, days $days${so:+, LIVINGWORLD_SETTINGS_OFF=$so}" >&2
  # The off list is always set (empty = off nothing) or unset, so an inherited value never leaks into a record or a determinism run.
  # LIVINGWORLD_DETERMINISM=1: the game logs a [LivingWorld:det] checksum per history day, so a difference shows its first day.
  local rc=0
  if [[ -n $so ]]; then
    env -u LIVINGWORLD_P1_INERT -u LIVINGWORLD_HISTORY_YEARS ${GOLDEN_YEARS:+LIVINGWORLD_HISTORY_YEARS=$GOLDEN_YEARS} ${inert:+LIVINGWORLD_P1_INERT=1} LIVINGWORLD_DETERMINISM=1 LIVINGWORLD_SETTINGS_OFF=$so RW_GAME_DIR=$G RW_SAVEDATA=$sd RW_LOG=$log RW_TIMEOUT=${RW_TIMEOUT:-$timeout} tools/autotest.sh "$days" "$plan" > "${log%.log}.out" 2>&1 || rc=$?
  else
    env -u LIVINGWORLD_SETTINGS_OFF -u LIVINGWORLD_P1_INERT -u LIVINGWORLD_HISTORY_YEARS ${GOLDEN_YEARS:+LIVINGWORLD_HISTORY_YEARS=$GOLDEN_YEARS} ${inert:+LIVINGWORLD_P1_INERT=1} LIVINGWORLD_DETERMINISM=1 RW_GAME_DIR=$G RW_SAVEDATA=$sd RW_LOG=$log RW_TIMEOUT=${RW_TIMEOUT:-$timeout} tools/autotest.sh "$days" "$plan" > "${log%.log}.out" 2>&1 || rc=$?
  fi
  if (( rc != 0 )); then
    echo "[history-golden] $label $tag: autotest exit $rc (see $log and ${log%.log}.summary)" >&2
    return 1
  fi
  extract "$log" > "$out"
  if ! grep -q "history\\] year=$lastyear " "$out" || ! grep -q 'history\] totals ' "$out"; then
    echo "[history-golden] $label $tag: the log has no complete history (year=$lastyear line and totals line missing): $log" >&2
    return 1
  fi
}

# The history lines and the per-day checksums of a game log, in log order: no timestamp and level, no wall-clock token, blanks collapsed.
extract() {
  grep -E '^[0-9:]+ +(INFO|WARN|ERROR) +\[LivingWorld:(history|det)\]' "$1" \
    | sed -E 's/^[0-9:]+ +[A-Z]+ +//; s/\b(ms|[a-z]\w*Ms)=[0-9.]+//g; s/ +/ /g; s/ +$//'
}

# The digests of the finished histories of a game log (one line per world; not in the goldens, whose lines stay as they are). ids= says how many thing ids history used.
digests() {
  grep -aoE '\[LivingWorld:chunk\] phase=[a-z]+ path=[a-z]+ digest=[0-9a-f]+ entries=[0-9]+ state=[0-9a-f]+ ids=[0-9]+' "$1"
}

tmp=$(mktemp -d)
trap 'rm -rf "$tmp"' EXIT

show_diff() { # a b: the first lines of the diff
  diff -u "$1" "$2" | head -n 60
}

case $cmd in
  determinism)
    run a "" "$tmp/a" & pa=$!
    run b "" "$tmp/b" & pb=$!
    wait $pa || fail=1
    wait $pb || fail=1
    [[ -z ${fail:-} ]] || exit 1
    for t in a b; do digests ".work/run/golden$suffix-$t.log" > "$tmp/$t.digests"; done
    [[ -s $tmp/a.digests && -s $tmp/b.digests ]] || { echo "[history-golden] determinism $label: a log has no digest of the finished history" >&2; exit 1; }
    cat "$tmp/a.digests" >> "$tmp/a"
    cat "$tmp/b.digests" >> "$tmp/b"
    if diff -q "$tmp/a" "$tmp/b" > /dev/null; then
      echo "[history-golden] determinism $label: identical ($(wc -l < "$tmp/a") lines; $(sed -E 's/.*(state=)/\1/' "$tmp/a.digests" | paste -sd ' '))"
    else
      echo "[history-golden] determinism $label: the two runs differ:"
      show_diff "$tmp/a" "$tmp/b"
      exit 1
    fi
    ;;
  record)
    run "rec${off:+-${off//,/+}}" "$off" "$tmp/rec" || exit 1
    mkdir -p "$golden_dir"
    commit=$(git rev-parse --short HEAD 2>/dev/null || echo unknown)
    [[ -z $(git status --porcelain --untracked-files=no -- . ':!CLAUDE.md' 2>/dev/null) ]] || commit+="+dirty"
    {
      echo "# commit=$commit runner=$G folder=${suffix:-all}${off:+ off=$off} plan=$plan days=$days years=$((lastyear + 1)) recorded=$(date +%F)"
      cat "$tmp/rec"
    } > "$golden"
    echo "[history-golden] recorded $golden ($(wc -l < "$tmp/rec") lines, commit $commit)"
    ;;
  compare)
    [[ -f $golden ]] || { echo "no golden $golden (record it first)" >&2; exit 2; }
    # The header names the plan, days and years the golden was recorded with: a run of another length is no comparison (older goldens without years= are not checked on it).
    header=$(grep -m1 '^# ' "$golden" || true)
    for pair in "plan=$plan" "days=$days" "years=$((lastyear + 1))"; do
      key=${pair%%=*}
      if [[ $header =~ (^|[[:space:]])$key=([^[:space:]]+) && ${BASH_REMATCH[2]} != "${pair#*=}" ]]; then
        echo "[history-golden] $golden was recorded with $key=${BASH_REMATCH[2]}, this run has $pair: not comparable" >&2
        exit 2
      fi
    done
    grep -v '^#' "$golden" > "$tmp/golden"
    run "cmp${off:+-${off//,/+}}" "$off" "$tmp/cmp" || exit 1
    if diff -q "$tmp/golden" "$tmp/cmp" > /dev/null; then
      echo "[history-golden] compare $label${off:+ (off: $off)}: clean against the golden ($(head -n 1 "$golden" | cut -c3-))"
    else
      echo "[history-golden] compare $label${off:+ (off: $off)}: DIFFERS from $golden:"
      show_diff "$tmp/golden" "$tmp/cmp"
      exit 1
    fi
    ;;
esac
