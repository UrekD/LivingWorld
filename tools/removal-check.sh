#!/usr/bin/env bash
# The removal gate for held towns (PLAN §4, specs/agency.md "A3 removal gate"): a town the colony holds must work in a game that
# does not have Living World. Two steps:
#   1. A normal autotest run of the plan agencyremoval makes six saves (the last two are described at the end): a world that held nothing and one that holds a town (taken through the
#      real assault path), each prepared for removing the mod ("LW-baseline", "LW-removal") and, as the isolated fixture for the claim that the
#      preparation is not what makes it load, not prepared ("LW-baseline-raw", "LW-removal-raw"; only the world parties are gone, which cannot
#      load without the mod). A held town's save has a sidecar file naming the town and its client faction.
#   2. A game with Core, the DLCs and the test-only mod tools/removal-probe (no Living World, no Harmony) loads each save from the main menu.
#      The probe checks the held town (a settlement of its client, not hostile; a trade session opens with tradeables; its map can be made,
#      attacked and removed), every pawn's ideo, then saves, reloads its own save and wants no error at all.
# A third run (the plan faithsremoval, only with the DLCs: it needs Ideology) makes four more saves, "LW-faiths-raw" (not prepared) and "LW-faiths" (the
# same world, prepared), of a world in which a faction holds a minor faith the mod added (specs/dlc.md, "Mod-removal safety"; a sidecar file names the
# faction and the faith), and of that world without it, "LW-faiths-baseline-raw" (saved before the adoption, not prepared) and "LW-faiths-baseline"
# (saved after the preparation, with the minor taken out again), the baseline of its load errors (the same run, so the same types of the mod). The probe checks that the faction still holds it, also after its own reload, and in every save that every faction's faiths are
# ordinary (no null, no duplicate, all registered).
# A run of the plan reeveremoval (in every configuration) makes three saves of one world: "LW-reeve-baseline-raw" (Cassandra), "LW-reeve-raw" (The Reeve, not prepared) and "LW-reeve"
# (The Reeve, prepared; a sidecar file for both). The probe wants Cassandra with all her comps, also after its own reload, and an incident within 10 days; no log may name the def LW_Reeve.
# Three runs of the plan threats-map (in every configuration) make "lw-help-visited" (prepared right after the map of a helped town closed), "lw-help-lasttown" (the same where both sides fell at the
# last town of its faction) and "lw-help-baseline" (prepared without a visit), the baseline of their load errors. The sidecar files of the first two name the town, its faction and every faction's goodwill, and the
# probe wants all of them unchanged, the faction alive, and no LW_ColonyRaidedTown in the save.
# The pair "LW-thoughts-raw" / "LW-thoughts" is the world with a memory of every LW_ thought on a colonist and a world pawn and a play log entry of every LW_ interaction and one as the last interaction of two pawns, saved before and after the preparation: the
# raw one must log LW_ defs a game without the mod could not load, the prepared one none (and no error beyond those of "LW-baseline"); an LW history event is recorded in both, and neither may log a HistoryEventDef error.
# Without Living World the component and every class of the mod "could not be found" in any of its saves, so zero errors cannot be asked of the
# load itself: the errors of a held town's load must all be among the errors of the load of the save that held nothing (numbers ignored).
# Usage: tools/removal-check.sh      Env: RIMWORLD_DIR, RW_GAME_DIR (as the other scripts), RW_RUNNER, RW_TIMEOUT, RW_NO_DLC=1 (Core only)
# Output: .work/removal/*.log; the last line is "[LivingWorld:test] PASS|FAIL plan=removal". Exit 0 PASS, 1 FAIL.
set -uo pipefail
# Autotest sets RW_WAIT_FOR itself. When it calls this script as its runner, clear the watcher before launching the game.
if [[ -n ${RW_REMOVAL_SAVE_RUNNER:-} ]]; then
  RW_WAIT_FOR= exec "$RW_REMOVAL_SAVE_RUNNER" "$@"
fi
root=$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)
cd "$root"
export RIMWORLD_DIR=${RIMWORLD_DIR:-$("$root/tools/rimworld-dir.sh")} || { echo "no RimWorld install found; set RIMWORLD_DIR" >&2; exit 1; }
runner=${RW_RUNNER:-$root/../colony-scale/tools/headless/run-game.sh}
game=${RW_GAME_DIR:-$RIMWORLD_DIR}
work=$root/.work/removal
mkdir -p "$work/make/Config" "$work/makef/Config" "$work/maker/Config" "$work/makeh/Config" "$work/probe/Config" "$work/probe/Saves" "$root/.work/run"
fail() { echo "[LivingWorld:test] FAIL plan=removal $*"; exit 1; }

mods() { # extra package ids...
  echo '<?xml version="1.0" encoding="utf-8"?>'
  echo '<ModsConfigData><version>1.7.4980 rev60</version><activeMods>'
  for m in "$@"; do echo "<li>$m</li>"; done
  echo '</activeMods><knownExpansions>'
  echo '<li>ludeon.rimworld.royalty</li><li>ludeon.rimworld.ideology</li><li>ludeon.rimworld.biotech</li><li>ludeon.rimworld.anomaly</li><li>ludeon.rimworld.odyssey</li>'
  echo '</knownExpansions></ModsConfigData>'
}
core=(ludeon.rimworld)
[[ -n ${RW_NO_DLC:-} ]] || core+=(ludeon.rimworld.royalty ludeon.rimworld.ideology ludeon.rimworld.biotech ludeon.rimworld.anomaly ludeon.rimworld.odyssey)

# The probe, built and linked into the install (like tools/link-mod.sh does for the mod).
dotnet build tools/removal-probe/Source/RemovalProbe.csproj -c Release -v quiet -nologo > "$work/build.log" 2>&1 || { tail -n 20 "$work/build.log"; fail "the probe did not build"; }
RIMWORLD_DIR=$game tools/link-mod.sh || fail "the mod is not linked"
dest=$game/Mods/LivingWorldRemovalProbe
if [[ ! -e $dest && ! -L $dest ]]; then ln -s "$root/tools/removal-probe" "$dest"; fi
[[ $(realpath -m "$dest") == "$(realpath "$root/tools/removal-probe")" ]] || fail "$dest is not the probe"

# 1. The saves.
make_saves() { # save-data folder, autotest plan, extra game arguments...
  RW_RUNNER=$root/tools/removal-check.sh RW_REMOVAL_SAVE_RUNNER=$runner \
    RW_SAVEDATA=$work/$1 RW_LOG=$work/$1.log tools/autotest.sh 1 "${@:2}" > "$work/$1.out" 2>&1
}
mods brrainz.harmony "${core[@]}" urekd.livingworld > "$work/make/Config/ModsConfig.xml"
rm -rf "$work/make/Saves"
make_saves make agencyremoval
rc=$?
[[ $rc -eq 0 ]] || { tail -n 30 "$work/make.out"; fail "the run that makes the saves ended with $rc"; }
names=(LW-baseline LW-removal LW-baseline-raw LW-removal-raw LW-thoughts LW-thoughts-raw)
for n in "${names[@]}"; do [[ -f $work/make/Saves/$n.rws ]] || fail "no save $n"; done
for n in LW-removal LW-removal-raw; do [[ -f $work/make/Saves/$n.info ]] || fail "no sidecar file for $n"; done

faithnames=()
if [[ -z ${RW_NO_DLC:-} ]]; then
  faithnames=(LW-faiths-baseline LW-faiths-baseline-raw LW-faiths LW-faiths-raw)
  mods brrainz.harmony "${core[@]}" urekd.livingworld > "$work/makef/Config/ModsConfig.xml"
  rm -rf "$work/makef/Saves"
  make_saves makef faithsremoval
  rc=$?
  [[ $rc -eq 0 ]] || { tail -n 30 "$work/makef.out"; fail "the run that makes the faith saves ended with $rc"; }
  for n in "${faithnames[@]}"; do [[ -f $work/makef/Saves/$n.rws ]] || fail "no save $n"; done
  for n in LW-faiths LW-faiths-raw; do [[ -f $work/makef/Saves/$n.info ]] || fail "no sidecar file for $n"; done
fi

reevenames=(LW-reeve-baseline-raw LW-reeve-raw LW-reeve)
mods brrainz.harmony "${core[@]}" urekd.livingworld > "$work/maker/Config/ModsConfig.xml"
rm -rf "$work/maker/Saves"
make_saves maker reeveremoval
rc=$?
[[ $rc -eq 0 ]] || { tail -n 30 "$work/maker.out"; fail "the run that makes the saves under The Reeve ended with $rc"; }
for n in "${reevenames[@]}"; do [[ -f $work/maker/Saves/$n.rws ]] || fail "no save $n"; done
for n in LW-reeve LW-reeve-raw; do [[ -f $work/maker/Saves/$n.info ]] || fail "no sidecar file for $n"; done

helpnames=(lw-help-baseline lw-help-visited lw-help-lasttown)
mods brrainz.harmony "${core[@]}" urekd.livingworld > "$work/makeh/Config/ModsConfig.xml"
rm -rf "$work/makeh/Saves"
for scene in baseline removal last-town; do
  make_saves makeh threats-map "-livingworld-threats-map=$scene"
  rc=$?
  [[ $rc -eq 0 ]] || { tail -n 30 "$work/makeh.out"; fail "the run that makes the save of the scene $scene ended with $rc"; }
done
for n in "${helpnames[@]}"; do [[ -f $work/makeh/Saves/$n.rws ]] || fail "no save $n"; done
for n in lw-help-visited lw-help-lasttown; do [[ -f $work/makeh/Saves/$n.info ]] || fail "no sidecar file for $n"; done

# 2. The loads, without the mod.
rm -rf "$work/probe/Saves"
mkdir -p "$work/probe/Saves"
cp "$work/make/Saves/"LW-*.rws "$work/make/Saves/"LW-*.info "$work/probe/Saves/"
if [[ ${#faithnames[@]} -gt 0 ]]; then cp "$work/makef/Saves/"LW-*.rws "$work/makef/Saves/"LW-*.info "$work/probe/Saves/"; fi
cp "$work/maker/Saves/"LW-*.rws "$work/maker/Saves/"LW-*.info "$work/probe/Saves/"
cp "$work/makeh/Saves/"lw-help-*.rws "$work/makeh/Saves/"lw-help-*.info "$work/probe/Saves/"
allnames=("${names[@]}" "${faithnames[@]}" "${reevenames[@]}" "${helpnames[@]}")
mods "${core[@]}" urekd.livingworldremovalprobe > "$work/probe/Config/ModsConfig.xml"
source "$root/tools/rw-slot.sh"
rw_slot_acquire
# The launcher's optional timing watcher can override a successful exit during cleanup.
for n in "${allnames[@]}"; do
  log=$work/probe-$n.log
  rm -f "$work/probe/Saves/LW-removal-probe.rws" || fail "stale probe save"
  rm -f -- "$log" || fail "cannot clear the probe log on $n"
  RW_SAVEDATA=$work/probe RW_LOG=$log RW_TIMEOUT=${RW_TIMEOUT:-900} RW_WAIT_FOR= \
    setsid --wait "$runner" "-removal-probe=$n" < /dev/null > "$work/probe-$n.out" 2>&1
  rc=$?
  line=$(grep -oE -m 1 '\[LivingWorld:test\] (PASS|FAIL) plan=removal([[:space:]].*|$)' "$log" 2>/dev/null | cut -c1-400)
  echo "[removal-check] $n: ${line:-no result}"
  [[ $rc -eq 0 ]] || fail "the probe exited $rc on $n"
  [[ -n $line ]] || fail "no result on $n"
  [[ $line == '[LivingWorld:test] PASS plan=removal'* ]] || fail "the probe did not pass on $n"
  if [[ $n == LW-reeve || $n == LW-reeve-raw ]]; then
    cp "$work/probe/Saves/LW-removal-probe.rws" "$work/maker/Saves/$n-copy.rws" || fail "no vanilla copy of $n"
    cp "$work/maker/Saves/$n.info" "$work/maker/Saves/$n-copy.info" || fail "no expected letters for $n"
  fi
done
# autotest.sh takes its own slot. Release the probe slot before asking for another.
exec {RW_SLOT_FD}>&-
for n in LW-reeve-raw LW-reeve LW-reeve-raw-copy LW-reeve-copy; do
  make_saves maker reeveremoval "-livingworld-loadsave=$n" || fail "return load of $n"
  grep -q "PASS plan=reeveremoval .*return $n," "$work/maker.log" || fail "no paused return inspection for $n"
  cp "$work/maker.log" "$work/return-$n.log" || fail "cannot keep return log"
done

# The errors of a held town's load are all among those of the load that held nothing.
errors() { grep -ohE "\[LivingWorld:removal\] load error: .*" "$1" | sed 's/^.*load error: //' | sort -u; }
pairs=("LW-baseline LW-removal" "LW-baseline-raw LW-removal-raw" "LW-baseline LW-thoughts" "LW-reeve-baseline-raw LW-reeve-raw" "lw-help-baseline lw-help-visited" "lw-help-baseline lw-help-lasttown")
if [[ ${#faithnames[@]} -gt 0 ]]; then pairs+=("LW-faiths-baseline LW-faiths" "LW-faiths-baseline-raw LW-faiths-raw"); fi
for pair in "${pairs[@]}"; do
  read -r base held <<< "$pair"
  new=$(comm -13 <(errors "$work/probe-$base.log") <(errors "$work/probe-$held.log"))
  if [[ -n $new ]]; then
    echo "$new" | sed 's/^/[removal-check] new load error: /'
    fail "the load of $held has errors the load of $base does not"
  fi
  echo "[removal-check] $held: $(errors "$work/probe-$held.log" | wc -l) load errors, none beyond those of $base"
done
# The Reeve's def is nowhere in a save, prepared or not.
for n in "${reevenames[@]}"; do
  if grep -q LW_Reeve "$work/probe-$n.log"; then
    grep LW_Reeve "$work/probe-$n.log" | head -n 5 | sed 's/^/[removal-check] LW_Reeve named: /'
    fail "the load of $n names the storyteller LW_Reeve"
  fi
done
# The mod's own thoughts and interactions: the save made before the preparation has memories and play log entries of LW_ defs, which a game without the mod cannot load (so this check can fail:
# it is the fixture's proof); the prepared one has none.
lwdef() { errors "$1" | grep -iE "could not load.*LW_"; }
[[ -n $(lwdef "$work/probe-LW-thoughts-raw.log") ]] || fail "the unprepared save LW-thoughts-raw does not log an LW_ def it could not load (the fixture proves nothing)"
if [[ -n $(lwdef "$work/probe-LW-thoughts.log") ]]; then
  lwdef "$work/probe-LW-thoughts.log" | sed 's/^/[removal-check] LW_ def not loaded: /'
  fail "the prepared save LW-thoughts logs an LW_ def it could not load"
fi
# The mod's history events (the fixture records one before the raw save) are positional in a save: neither of the two may log a HistoryEventDef it could not load.
for n in LW-thoughts-raw LW-thoughts; do
  if [[ -n $(errors "$work/probe-$n.log" | grep -iE "HistoryEventDef") ]]; then
    errors "$work/probe-$n.log" | grep -iE "HistoryEventDef" | sed 's/^/[removal-check] history event error: /'
    fail "the save $n logs a HistoryEventDef it could not load"
  fi
done
echo "[removal-check] LW-thoughts: no LW_ def it could not load ($(lwdef "$work/probe-LW-thoughts-raw.log" | wc -l) in the raw save)"
echo "[LivingWorld:test] PASS plan=removal ${#allnames[@]} saves"
