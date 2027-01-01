#!/usr/bin/env bash
# The upgrade gate: a save made with an earlier release must load and play in this checkout's build.
# Profiles (default dlc nodlc golden):
#   dlc / nodlc (all expansions / Core only), three steps each:
#     1. the OLD package (its files, copied; never modified) is linked into the game and a normal autotest run of 5 days leaves a save ("LivingWorldAutotest", saved halfway), under
#        the settings file a player of that release would have (tools/upgrade-settings/vX.Y.Z.xml, chosen by the old package's modVersion);
#     2. the old package plays that save itself (its own `upgrade` plan: `load` lets the road tests' caravans be ambushed, and the encounter map then waits for ever to be drawn),
#        as the baseline of the log noise that is not ours. A game of its that stands still or ends without a verdict fails the profile: that is a freeze, never noise;
#     3. this checkout's build loads a copy of the save from the main menu (-livingworld-loadsave, plan `upgrade`, Testing/UpgradeChecks.cs), plays the days, saves and reloads
#        halfway (the round trip with this build), and judges: no error, rulers (a leader per faction, deaths in the first 2 days against the in-play chance), new state valid,
#        parties keep travelling, settings resolved against the file, traffic launches, bandit camps (a case: the pity camp must come when it was due), the round trip.
#        With --days 20 or more it saves and reloads twice, on days 10 and 13, and judges the first town threat: none in the 15 free days, then one, once.
#   cases: required released saves described in tools/upgrade-settings/cases.md.
#   golden: step 3 only, for every long-played save under <repo>/.work/golden-saves/*/*.rws (made by earlier releases, never committed; the mod list comes from the .txt next to it,
#     the settings file from the .settings.xml next to it).
# Usage: tools/upgrade-check.sh [--days N] <old-package-dir> [dlc] [nodlc] [golden] [cases]     (old package = the mod folder of the previous release, e.g. dist/release/stage-v0.1.0/LivingWorld)
# Env: RW_GAME_DIR (install to run; default ~/RimWorld-linux-c, so a normal autotest run on the main install is never the reader of the link; its Mods/LivingWorld link is pointed at the old package and put back at where it pointed before, under an exclusive lock on
#      <link>.lock for the whole run), RW_RUNNER (as autotest.sh), UPGRADE_DAYS (same as --days; days played after the upgrade, default 15),
#      RW_TIMEOUT (per game; default 1500 s for the old package's 5-day run, 600 s + 60 s per day for the others), UPGRADE_WORK (default .work/upgrade),
#      UPGRADE_GOLDEN (default the .work/golden-saves of the main checkout)
# Output: <work>/summary.txt, logs <work>/<profile>/*.log. Exit 0 when every save that ran passed (skips listed last, no bump):
#   1 a profile fails, 2 a save ran with no result or no save ran; timing-only verdicts add per-attempt daily median/worst, build + old run.
set -uo pipefail
root=$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)
cd "$root" || exit 2
days=${UPGRADE_DAYS:-15}
while [[ ${1:-} == --* ]]; do
  case $1 in
    --days) days=${2:?--days needs a number}; shift 2 ;;
    *) echo "unknown option $1" >&2; exit 2 ;;
  esac
done
[[ $days =~ ^[0-9]+$ && $days -ge 2 ]] || { echo "[upgrade-check] --days must be a number of at least 2" >&2; exit 2; }
old_src=${1:?usage: tools/upgrade-check.sh [--days N] <old-package-dir> [dlc] [nodlc] [golden] [cases]}
shift
profiles=("$@")
[[ ${#profiles[@]} -gt 0 ]] || profiles=(dlc nodlc golden)
[[ -f $old_src/Assemblies/LivingWorld.dll && -d $old_src/Defs ]] || { echo "[upgrade-check] $old_src is not a Living World package (no Assemblies/LivingWorld.dll)" >&2; exit 2; }
RIMWORLD_DIR=${RIMWORLD_DIR:-$("$root/tools/rimworld-dir.sh")} || { echo "no RimWorld install found; set RIMWORLD_DIR" >&2; exit 2; }
export RIMWORLD_DIR
game=${RW_GAME_DIR:-$HOME/RimWorld-linux-c}
runner=${RW_RUNNER:-$root/../colony-scale/tools/headless/run-game.sh}
work=${UPGRADE_WORK:-$root/.work/upgrade}
old_timeout=${RW_TIMEOUT:-1500}
new_timeout=${RW_TIMEOUT:-$(( 600 + 60 * days ))}
common=$(git -C "$root" rev-parse --path-format=absolute --git-common-dir 2>/dev/null || true)
golden=${UPGRADE_GOLDEN:-$(dirname "${common:-$root/.git}")/.work/golden-saves}
link=$game/Mods/LivingWorld
[[ ! -e $link || -L $link ]] || { echo "[upgrade-check] $link is a real folder; move it away first" >&2; exit 2; }
mkdir -p "$work" "$root/.work/run"
summary=$work/summary.txt
: > "$summary"
say() { echo "$*" | tee -a "$summary"; }

# --- the old package: version, binary, settings file of that release
old_version=$(sed -nE 's|.*<modVersion>([^<]+)</modVersion>.*|\1|p' "$old_src/About/About.xml" 2>/dev/null | head -1)
old_sha=$(sha256sum "$old_src/Assemblies/LivingWorld.dll" | cut -d' ' -f1)
need_old=
for pr in "${profiles[@]}"; do [[ $pr == dlc || $pr == nodlc ]] && need_old=1; done
old_settings_file=$root/tools/upgrade-settings/v${old_version%-rc*}.xml # a release candidate has the settings of its release
if [[ -n $need_old && ( -z $old_version || ! -f $old_settings_file ) ]]; then
  echo "[upgrade-check] no settings file for the old package (modVersion '${old_version}'): add tools/upgrade-settings/v<modVersion>.xml" >&2
  exit 2
fi

# --- this checkout's build: first, so a build failure leaves the link alone
echo "[upgrade-check] building this checkout"
make build > "$work/build.log" 2>&1 || { tail -n 20 "$work/build.log"; echo "[upgrade-check] the build failed" >&2; exit 2; }
new_pkg=$root/Mods/LivingWorld

# --- the install link: exclusive for the whole run, put back to its previous target, asserted around every game
exec 9>"$link.lock"
flock -n 9 || { echo "[upgrade-check] another upgrade check holds $link.lock" >&2; exit 2; }
orig_target=$(readlink "$link" || true)
link_changed=
expected_target=
# shellcheck disable=SC2329 # invoked from the EXIT trap below
restore_link() {
  [[ -n $link_changed ]] || return 0
  if [[ -n $orig_target ]]; then ln -sfn "$orig_target" "$link"; else rm -f "$link"; fi
}
trap restore_link EXIT
point_link() { ln -sfn "$1" "$link"; link_changed=1; expected_target=$1; }
# run() works in a subshell (its output is captured), so a moved link is left as a marker that the main shell turns into an exit (abort_check).
assert_link() {
  [[ $(readlink "$link" || true) == "$expected_target" ]] && return 0
  echo "$link points at '$(readlink "$link" || true)', expected '$expected_target'" > "$work/ABORT"
}
abort_check() {
  [[ -f $work/ABORT ]] || return 0
  say "ABORT: $(<"$work/ABORT"): another process moved the link, no result from this run can be trusted"
  exit 2
}
rm -f "$work/ABORT"

rm -rf "$work/old"
mkdir -p "$work/old"
cp -R "$old_src" "$work/old/LivingWorld"
say "old package $old_src: modVersion ${old_version:-?}, LivingWorld.dll sha256 $old_sha; days after the upgrade: $days; this build $(git -C "$root" rev-parse --short HEAD)$(git -C "$root" diff --quiet HEAD -- Mods 2>/dev/null || echo '+uncommitted')"

mods() { # package ids...
  echo '<?xml version="1.0" encoding="utf-8"?>'
  echo "<ModsConfigData><version>$(<"$game/Version.txt")</version><activeMods>"
  for m in "$@"; do echo "<li>$m</li>"; done
  echo '</activeMods><knownExpansions>'
  echo '<li>ludeon.rimworld.royalty</li><li>ludeon.rimworld.ideology</li><li>ludeon.rimworld.biotech</li><li>ludeon.rimworld.anomaly</li><li>ludeon.rimworld.odyssey</li>'
  echo '</knownExpansions></ModsConfigData>'
}

# run <timeout> <savedata> <log> <days> <plan> [args...]: one game through autotest.sh, the link asserted before and after; the result line of the log is what counts.
run() {
  local to=$1 sd=$2 log=$3
  shift 3
  assert_link
  [[ -f $work/ABORT ]] && return 0
  RW_GAME_DIR=$game RW_RUNNER=$runner RW_SAVEDATA=$sd RW_LOG=$log RW_TIMEOUT=$to tools/autotest.sh "$@" > "${log%.log}.out" 2>&1
  assert_link
  result "$log"
}
result() { grep -aohE 'LivingWorld:test\] (PASS|FAIL) plan=.*' "$1" 2>/dev/null | head -1 | sed 's/^LivingWorld:test\] //'; }
# first line of a log matching a pattern, without the stack lines the game prints under every message
lg() { grep -a "$1" "$2" 2>/dev/null | grep -av '^[0-9:]* *at ' | head -1; }
errors() { grep -aE '^[0-9:]+ +ERROR' "$1" 2>/dev/null | sed -E 's/^[0-9:]+ +//; s/[0-9]+/N/g' | cut -c1-200 | sort -u; }
# true when a FAIL result's only problem is the daily-step timing guard (WorldChecks), a performance guard that fails under machine load
timing_only() {
  [[ $1 == FAIL* && $1 == *"daily step over budget"* ]] || return 1
  local rest
  rest=$(sed -E 's/.*PROBLEMS: //; s/daily step over budget on [0-9]+ days \(worst [0-9.]+ ms, budget [0-9]+\)//g; s/[; ]//g' <<< "$1")
  [[ -z $rest ]]
}

# timing_excused <result> <load at that attempt>: the timing failure is explained by the machine only when the 1-minute load average was at least the core count and the worst step is within 10x the budget.
timing_excused() {
  awk -v ld="$2" -v cores="$(nproc)" -v res="$1" 'BEGIN {
    if (ld + 0 < cores + 0) exit 1
    n = split(res, a, "worst "); if (n < 2) exit 1
    for (i = 2; i <= n; i++) { w = a[i] + 0; split(a[i], b, "budget "); bud = b[2] + 0; if (bud <= 0 || w > 10 * bud) exit 1 }
    exit 0 }'
}

# daily_step_stats <log>: the median and the worst daily step of a run, from the log's dailyMs= lines (the zero cold start excluded;
# a day is logged twice, which moves neither the median nor the worst); no output and rc 1 when the log has none.
daily_step_stats() {
  grep -ao 'dailyMs=[0-9.]*' "$1" 2>/dev/null | cut -d= -f2 | awk '$1 + 0 > 0' | sort -n | awk '
    { v[NR] = $1 }
    END { if (!NR) exit 1
          m = (NR % 2) ? v[(NR + 1) / 2] : (v[NR / 2] + v[NR / 2 + 1]) / 2
          printf "median %.1f ms, worst %.1f ms (%d samples)", m, v[NR], NR }'
}

status=0
bump() { (( $1 > status )) && status=$1; return 0; }
ran_saves=0 # saves this run loaded into the game (pass, fail or no result alike: everything new_run was called for)
skipped=()  # golden saves without a mod list: reported beside them and listed in the last line; they do not raise the exit code

# new_run <profile dir> <profile label> <dlcs> <save name> <save file> <config dir> [<baseline log>]: step 3 and the report.
new_run() {
  local p=$1 profile=$2 dlcs=$3 name=$4 save=$5 cfg=$6 baselog=${7:-}
  local expect=() rn='' attempt L sum tb
  ran_saves=$((ran_saves + 1))
  [[ -f $cfg/Mod_LivingWorld_LivingWorldMod.xml ]] && expect=(-livingworld-settings-expected)
  mkdir -p "$p/new/Saves"
  rm -rf "$p/new/Config"
  cp -R "$cfg" "$p/new/Config"
  point_link "$new_pkg"
  # A timing guard can fail under load: rerun only when the first attempt failed that guard alone; any other failure is final.
  local first_timing='' all_timing=1 excused=1 load
  for attempt in 1 2; do
    cp "$save" "$p/new/Saves/$name.rws"
    echo "[upgrade-check] $profile: this build loads the save (attempt $attempt)"
    rn=$(run "$new_timeout" "$p/new" "$p/new.log" "$days" upgrade "-livingworld-loadsave=$name" "${expect[@]}")
    abort_check
    [[ $rn == PASS* ]] && break
    cp "$p/new.log" "$p/new-attempt$attempt.log"
    say "$profile: attempt $attempt did not pass: ${rn:0:300}"
    if timing_only "$rn"; then
      load=$(cut -d' ' -f1 /proc/loadavg)
      timing_excused "$rn" "$load" || excused=
      [[ $attempt == 1 ]] && first_timing=1
    else all_timing=; break; fi
  done
  L=$p/new.log
  sum=$(lg '\[LivingWorld:upgrade\] summary' "$L")
  kv() { sed -nE "s/.* $1=([^ ]+).*/\1/p" <<< "$sum"; }
  local settings_pass settings_fail rl r2 traffic bandits rt rtw new_errors
  settings_pass=$(grep -a '\[LivingWorld:upgrade\] PASS settings-' "$L" | grep -avc '^[0-9:]* *at ')
  settings_fail=$(grep -a '\[LivingWorld:upgrade\] FAIL settings-' "$L" | grep -avc '^[0-9:]* *at ')
  rl=$(lg 'upgrade\] [A-Z]* rulers-load' "$L" | sed -E 's/.*rulers-load: //')
  r2=$(lg 'upgrade\] [A-Z]* rulers-2d' "$L" | sed -E 's/.*rulers-2d: //')
  traffic=$(lg 'upgrade\] [A-Z]* traffic:' "$L" | sed -E 's/.*traffic: //')
  bandits=$(lg 'upgrade\] [A-Z]* bandits:' "$L" | sed -E 's/^.*(PASS|FAIL|INFO) bandits: /\1 /')
  rt=$(lg 'upgrade\] [A-Z]* round-trip' "$L" | sed -E 's/.*(PASS|FAIL) round-trip: .*/\1/')
  rtw=$(lg 'LivingWorld:test\] round trip ok' "$L" | grep -c .)
  if [[ -n $baselog ]]; then new_errors=$(comm -13 <(errors "$baselog") <(errors "$L")); else new_errors=$(errors "$L"); fi
  say ""
  say "== $profile ($dlcs) =="
  say "| days | errors | rulers before/at load/end | deaths in 2 d | settings | merchants / npc visits | camps (pity) | no-tile launches | round trip (cases / WorldChecks) | result |"
  say "|---|---|---|---|---|---|---|---|---|---|"
  say "| $(kv days) | $(kv errors) | $(kv rulersBefore)/$(kv rulersAtLoad)/$(kv rulersEnd) | $(sed -nE 's/.*replaced in 2 days ([0-9]+) \(by age ([0-9]+)\), expected ([0-9.]+).*/\1 (age \2), expected \3/p' <<< "$r2") | ${settings_pass} pass ${settings_fail} fail | $(kv merchants) / $(kv npcVisits) | $(kv camps) ($(kv pity)) | $(kv noTile) | ${rt:-none} / $([[ $rtw -gt 0 ]] && echo ok || echo none) | ${rn:0:60} |"
  [[ -n $baselog ]] && say "old package playing its own save: ${rb:-no result} (errors in its log: $(errors "$baselog" | wc -l) kinds)"
  say "traffic: $traffic"
  say "bandits: $bandits"
  say "rulers at load: $rl"
  say "rulers 2 days: $r2"
  local lbl_new="" lbl_none=""
  if [[ -n $baselog ]]; then lbl_new=" that the old package's own log of the same save lacks"; lbl_none=" beyond those of the old package's own run"; fi
  if [[ -n $new_errors ]]; then say "error kinds in this build's log${lbl_new}:"; echo "$new_errors" | sed 's/^/  /' | tee -a "$summary"; else say "no error kind${lbl_none}"; fi
  say "cases:"
  grep -a '\[LivingWorld:upgrade\] \(PASS\|FAIL\|INFO\)' "$L" | grep -av '^[0-9:]* *at ' | sed -E 's/^[0-9:]+ +INFO \[LivingWorld\] \[LivingWorld:upgrade\] /  /' | cut -c1-500 | tee -a "$summary"
  # The result: a pass needs the summary line (the plan ran to its end); a timing-guard-only failure counts as a pass with a note only when every failed attempt was that guard alone.
  # Timing-only verdicts carry each attempt's daily steps (a rerun keeps attempt 1's log) and of the old package's run, where one exists.
  if [[ -n $first_timing || -n $all_timing ]]; then
    tb="; daily steps: this build attempt 2 $(daily_step_stats "$L" || echo has none)"
    [[ -f $p/new-attempt1.log ]] && tb+="; attempt 1 $(daily_step_stats "$p/new-attempt1.log" || echo has none)"
    [[ -n $baselog ]] && tb+="; the old package's own run of the same save $(daily_step_stats "$baselog" || echo has none)"
  fi
  if [[ -z $sum ]]; then say "RESULT $profile: FAIL no summary line in the log (the plan did not run to its end): ${rn:-no result}"; bump 2
  elif [[ $rn == PASS* ]]; then
    if [[ -n $first_timing ]]; then say "RESULT $profile: PASS (attempt 1 failed only the daily-step timing guard, at load average $(cut -d' ' -f1 /proc/loadavg) on $(nproc) cores; attempt 2 passed)$tb"; else say "RESULT $profile: PASS"; fi
  elif [[ -n $all_timing && -z $excused ]]; then say "RESULT $profile: FAIL timing guard failed without the machine to blame (load average below $(nproc) at an attempt, or a step over 10x its budget): ${rn:0:300}$tb"; bump 1
  elif [[ -n $all_timing ]]; then say "RESULT $profile: PASS-with-note (every upgrade case passed; only the daily-step timing guard failed, on every attempt, at load average $(cut -d' ' -f1 /proc/loadavg) on $(nproc) cores: ${rn:0:200})$tb"
  else say "RESULT $profile: FAIL ${rn:-no result}"; if [[ -n $rn ]]; then bump 1; else bump 2; fi; fi
}

# Separate from the ad hoc golden directory. A missing case must make this run red.
released_case() {
  local version=$1 name=$2 days=$3 base="$golden/v$1/$2" p="$work/case-$2" ids
  local cfg="$root/tools/upgrade-settings/v$1.xml"
  ids=$(sed -nE 's/^mod list[^:]*: //p' "$base.txt" 2>/dev/null | head -1 | tr ',' ' ')
  if [[ ! -s $base.rws || -z $ids || ! -s $cfg ]]; then
    say "FAIL $name: need $base.rws, its .txt mod list and $cfg"
    bump 2
    return
  fi
  rm -rf "$p"
  mkdir -p "$p/cfg"
  # shellcheck disable=SC2086
  mods $ids > "$p/cfg/ModsConfig.xml" || { bump 2; return; }
  cp "$cfg" "$p/cfg/Mod_LivingWorld_LivingWorldMod.xml" || { bump 2; return; }
  local new_timeout=${RW_TIMEOUT:-$((600 + 60 * days))}
  new_run "$p" "$name" "v$version" "$name" "$base.rws" "$p/cfg"
  if [[ -z $(lg "upgrade\] PASS $name:" "$p/new.log") ]]; then
    say "FAIL $name: no case verdict"
    bump 1
  fi
}

for profile in "${profiles[@]}"; do
  case $profile in
    dlc|nodlc)
      if [[ $profile == dlc ]]; then core=(ludeon.rimworld ludeon.rimworld.royalty ludeon.rimworld.ideology ludeon.rimworld.biotech ludeon.rimworld.anomaly ludeon.rimworld.odyssey); dlcs="Royalty+Ideology+Biotech+Anomaly+Odyssey"
      else core=(ludeon.rimworld); dlcs="Core only"; fi
      p=$work/$profile
      rm -rf "$p"
      mkdir -p "$p/old/Config"
      mods brrainz.harmony "${core[@]}" urekd.livingworld > "$p/old/Config/ModsConfig.xml"
      cp "$old_settings_file" "$p/old/Config/Mod_LivingWorld_LivingWorldMod.xml"

      # 1. the old save (the old run is rerun only when it left no save)
      point_link "$work/old/LivingWorld"
      echo "[upgrade-check] $profile: old package makes the save"
      save=$p/old/Saves/LivingWorldAutotest.rws
      r=
      for attempt in 1 2; do
        rm -rf "$p/old/Saves"
        r=$(run "$old_timeout" "$p/old" "$p/old.log" 5 normal)
        abort_check
        [[ -f $save ]] && break
        say "$profile: the old package's run, attempt $attempt, left no save: ${r:0:200}"
      done
      # The save is written halfway through the old run: what ends that run later (a timing guard under load) does not change it, and is reported beside it.
      if [[ ! -f $save ]]; then
        say "$profile: the old package did not leave a save (result: ${r:-none})"
        bump 2
        continue
      fi
      say "$profile: old save $(du -k "$save" | cut -f1) KB made by the old package; its own run ended: ${r:0:300}"

      # 2. the old package plays its own save (the baseline of the noise)
      mkdir -p "$p/base/Saves"
      cp -R "$p/old/Config" "$p/base/Config"
      cp "$save" "$p/base/Saves/"
      echo "[upgrade-check] $profile: old package plays its save (baseline)"
      # shellcheck disable=SC2030 # false positive: run() never touches status, only bump() does, in this shell
      rb=$(run "$new_timeout" "$p/base" "$p/base.log" "$days" upgrade -livingworld-loadsave=LivingWorldAutotest -livingworld-settings-expected)
      abort_check
      if [[ -z $rb || $rb == *" watchdog: "* ]]; then say "RESULT $profile baseline: FAIL the old package's own game did not run to its end: ${rb:-no result}"; bump 1; fi

      # 3. this build loads a copy of the save
      new_run "$p" "$profile" "$dlcs" LivingWorldAutotest "$save" "$p/old/Config" "$p/base.log"
      ;;
    cases)
      released_case 0.21.0 fighters21 15
      released_case 0.20.0 captives20 20
      released_case 0.21.0 orders21 15
      released_case 0.5.2 history052 15
      released_case 0.21.0 war21 15
      released_case 0.1.0 forests01 15
      ;;
    golden)
      shopt -s nullglob
      saves=("$golden"/*/*.rws)
      shopt -u nullglob
      if [[ ${#saves[@]} -eq 0 ]]; then say "golden: no saves under $golden/*/*.rws"; bump 2; continue; fi
      for f in "${saves[@]}"; do
        name=$(basename "$f" .rws)
        rel=$(basename "$(dirname "$f")")
        txt=${f%.rws}.txt
        label=golden-$rel-$name
        p=$work/$label
        rm -rf "$p"
        mkdir -p "$p/cfg"
        ids=$(sed -nE 's/^mod list[^:]*: //p' "$txt" 2>/dev/null | head -1 | tr ',' ' ')
        if [[ -z $ids ]]; then say "$label: no mod list in $txt; skipped"; skipped+=("$label"); continue; fi
        # shellcheck disable=SC2086
        mods $ids > "$p/cfg/ModsConfig.xml"
        [[ -f ${f%.rws}.settings.xml ]] && cp "${f%.rws}.settings.xml" "$p/cfg/Mod_LivingWorld_LivingWorldMod.xml"
        new_run "$p" "$label" "$(sed -nE 's/^DLCs: //p' "$txt" | head -1)" "$name" "$f" "$p/cfg"
      done
      ;;
    *) echo "[upgrade-check] unknown profile $profile (dlc, nodlc, golden, cases)" >&2; bump 2 ;;
  esac
done
# shellcheck disable=SC2031 # false positive: status is only ever changed by bump() in this shell
if (( ran_saves == 0 && status == 0 )); then say "no save ran at all"; status=2; fi
(( ${#skipped[@]} )) && say "skipped (no mod list): ${skipped[*]}"
# shellcheck disable=SC2031 # bump() runs in this shell; the info is a false positive on the $(...) expansions elsewhere
exit "$status"
