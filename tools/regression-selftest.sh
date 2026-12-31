#!/usr/bin/env bash
# Self-test of the setup handling and the summary of tools/regression.sh (its `scheduled`, `run`, `wavec` and `summary` definitions, with a stub autotest): a required compat wave C run whose
# save-data folder exists without Config/ModsConfig.xml must leave a failing result in the summary, so must a required run whose config copy fails after the preflight (STRICT) and one whose
# launcher dies before it writes a log; an optional plan with no folder stays skipped, a good folder runs, and the summary fails exactly when a scheduled run has no passing result.
set -uo pipefail
root=$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)
script=${REGRESSION_SH:-$root/tools/regression.sh}
tmp=$(mktemp -d)
trap 'rm -rf "$tmp"' EXIT
mkdir -p "$tmp/tools" "$tmp/.work/run" "$tmp/heavy/Mods/M" "$tmp/wave/Mods/W" "$tmp/bare/Mods" "$tmp/empty" "$tmp/ok/Config"
touch "$tmp/ok/Config/ModsConfig.xml"
# The plan name is the stub's second argument: "nolog" is a launcher that fails before it writes its log (the real one: a runner that cannot be executed). The stub logs the game install it was given.
printf '#!/usr/bin/env bash\n[[ $2 == nolog ]] && exit 127\necho "[LivingWorld:test] PASS plan=$2 game=$RW_GAME_DIR" > "$RW_LOG"\n' > "$tmp/tools/autotest.sh"
chmod +x "$tmp/tools/autotest.sh"
cd "$tmp" || exit 2
P=4 G=$tmp H=$tmp/heavy
eval "$(sed -n '/^scheduled=()/p;/^run() {/,/^}/p;/^wavec() {/,/^}/p;/^summary() {/,/^}/p' "$script")"
wavec empty 1 normal "$tmp/empty" M
wavec missing 1 normal "$tmp/none" M
wavec ok 1 normal "$tmp/ok" M
wavec nolog 1 nolog "$tmp/ok" M
# Compat wave D: WAVE_DIR names another install for one call. Without the mod in it the run is a setup failure that names that install; with it the run happens there; a later plain call reads $H again.
WAVE_DIR=$tmp/bare wavec wavebare 1 normal "$tmp/ok" W
WAVE_DIR=$tmp/wave wavec wavegood 1 normal "$tmp/ok" W
wavec waveplain 1 normal "$tmp/ok" W
GAME=$tmp STRICT=1 run strictcp 1 normal "$tmp/empty"
run optional 1 normal "$tmp/empty"
wait
status=0
expect() { # name pattern
  if grep -qE "$2" ".work/run/reg-$1.log" 2>/dev/null; then echo "ok   $1"; else echo "FAIL $1: expected /$2/ in its log, got: $(cat ".work/run/reg-$1.log" 2>&1)"; status=1; fi
}
expect empty 'LivingWorld:test\] FAIL setup'
expect missing 'LivingWorld:test\] FAIL setup'
expect ok "LivingWorld:test\\] PASS plan=normal game=$tmp/heavy\$"
expect wavebare "LivingWorld:test\\] FAIL setup: missing $tmp/bare/Mods/W\$"
expect wavegood "LivingWorld:test\\] PASS plan=normal game=$tmp/wave\$"
expect waveplain "LivingWorld:test\\] FAIL setup: missing $tmp/heavy/Mods/W\$"
expect strictcp 'LivingWorld:test\] FAIL setup: cannot copy'
[[ ! -e .work/run/reg-optional.log ]] && echo "ok   optional (skipped)" || { echo "FAIL optional: left a log"; status=1; }
[[ ! -e .work/run/reg-nolog.log ]] && echo "ok   nolog (launcher left no log)" || { echo "FAIL nolog: the stub left a log"; status=1; }
out=$(summary); rc=$?
echo "$out"
(( rc != 0 )) && echo "ok   summary fails with a failing run" || { echo "FAIL summary: exit 0 with failing runs"; status=1; }
for want in 'empty +.*FAIL setup' 'missing +.*FAIL setup' 'strictcp +.*FAIL setup' 'nolog +no result' 'ok +.*PASS' 'wavebare +.*FAIL setup' 'wavegood +.*PASS' 'waveplain +.*FAIL setup'; do
  grep -qE "^$want" <<< "$out" && echo "ok   summary line /$want/" || { echo "FAIL summary: no line /$want/"; status=1; }
done
grep -q '^optional' <<< "$out" && { echo "FAIL summary: lists the skipped optional plan"; status=1; } || echo "ok   summary omits the skipped plan"
scheduled=(ok); out=$(summary); rc=$?
(( rc == 0 )) && echo "ok   summary passes when every scheduled run passed" || { echo "FAIL summary: exit $rc with only a passing run"; status=1; }
scheduled=(ok nolog); out=$(summary); rc=$?
(( rc != 0 )) && echo "ok   summary fails for a launcher with no log beside a passing run" || { echo "FAIL summary: exit 0 though a scheduled run left no log"; status=1; }

# Run the removal gate in a scratch checkout with stub builds, saves and probes.
removal=$tmp/removal
mkdir -p "$removal/tools/removal-probe" "$removal/bin" "$removal/Mods"
cp "$root/tools/"{removal-check,link-mod}.sh "$removal/tools/"
printf '#!/usr/bin/env bash\nexit 0\n' > "$removal/bin/dotnet"
printf 'rw_slot_acquire() { :; }\n' > "$removal/tools/rw-slot.sh"
cat > "$removal/tools/autotest.sh" <<'EOF'
#!/usr/bin/env bash
RW_WAIT_FOR=verdict "$RW_RUNNER" "-livingworld-test=$1" "-livingworld-plan=$2" || exit $?
mkdir -p "$RW_SAVEDATA/Saves"
case $2 in
  agencyremoval)
    touch "$RW_SAVEDATA/Saves/"{LW-baseline,LW-removal,LW-baseline-raw,LW-removal-raw,LW-thoughts,LW-thoughts-raw}.rws
    touch "$RW_SAVEDATA/Saves/"{LW-removal,LW-removal-raw}.info
    ;;
  faithsremoval)
    touch "$RW_SAVEDATA/Saves/"{LW-faiths-baseline,LW-faiths-baseline-raw,LW-faiths,LW-faiths-raw}.rws
    touch "$RW_SAVEDATA/Saves/"{LW-faiths,LW-faiths-raw}.info
    ;;
  reeveremoval)
    touch "$RW_SAVEDATA/Saves/"{LW-reeve-baseline-raw,LW-reeve-raw,LW-reeve}.rws
    touch "$RW_SAVEDATA/Saves/"{LW-reeve,LW-reeve-raw}.info
    ;;
esac
EOF
cat > "$removal/runner" <<'EOF'
#!/usr/bin/env bash
if [[ $1 == -livingworld-test=* ]]; then
  if [[ $PROBE_RESULT == watcher && ${RW_WAIT_FOR-unset} != '' ]]; then exit 1; fi
  exit 0
fi
save=${1#-removal-probe=}
if [[ $save == LW-removal ]]; then
  case $PROBE_RESULT in
    stale) exit 0 ;;
    empty) : > "$RW_LOG"; exit 0 ;;
    diagnostic)
      echo "19:43:03  INFO [LivingWorld:test] FAIL plan=removal save=$save PROBLEMS: expected PASS after reload" > "$RW_LOG"
      exit 0
      ;;
  esac
fi
echo "[LivingWorld:test] PASS plan=removal save=$save" > "$RW_LOG"
if [[ $save == LW-thoughts-raw ]]; then
  echo '[LivingWorld:removal] load error: could not load LW_Thought' >> "$RW_LOG"
fi
if [[ $save == LW-removal && $PROBE_RESULT == exit42 ]]; then exit 42; fi
EOF
chmod +x "$removal/bin/dotnet" "$removal/tools/autotest.sh" "$removal/runner"
expect_removal() { # runner result, expected exit, expected last line, RW_NO_DLC (defaults to 1)
  local out rc last
  out=$(PATH=$removal/bin:$PATH RIMWORLD_DIR=$removal RW_GAME_DIR=$removal RW_NO_DLC=${4-1} \
    RW_RUNNER=$removal/runner PROBE_RESULT=$1 "$removal/tools/removal-check.sh" 2>&1); rc=$?
  last=${out##*$'\n'}
  if [[ $rc == "$2" && $last == "$3" ]]; then
    echo "ok   removal probe $1: $last (exit $rc)"
  else
    echo "FAIL removal probe $1: gate exit $rc, last line: $last"
    status=1
  fi
}
expect_removal exit42 1 '[LivingWorld:test] FAIL plan=removal the probe exited 42 on LW-removal'
# The passing run leaves a log for the following run whose probe writes nothing.
expect_removal pass 0 '[LivingWorld:test] PASS plan=removal 9 saves'
expect_removal stale 1 '[LivingWorld:test] FAIL plan=removal no result on LW-removal'
expect_removal empty 1 '[LivingWorld:test] FAIL plan=removal no result on LW-removal'
expect_removal diagnostic 1 '[LivingWorld:test] FAIL plan=removal the probe did not pass on LW-removal'
expect_removal watcher 0 '[LivingWorld:test] PASS plan=removal 13 saves' ''
exit $status
