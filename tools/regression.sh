#!/usr/bin/env bash
# Regression suite: runs the autotest plans in parallel on the native Linux build (no Wine lock) and prints one
# PASS/FAIL line per plan. Core plans need only Harmony + the game; the compat plans run when their save-data
# folders exist (.work/savedata-hosp with Hospitality enabled, .work/savedata-sp with Hospitality + Spaceports,
# .work/savedata-voe with VEF + Vanilla Outposts Expanded, and only when $RW_GAME_DIR/Mods has VOE; see docs/compat-hospitality-spaceports.md for those mods). The no-DLC runs (normal-nodlc, oath-nodlc, history-nodlc, history-prelanding-nodlc, faiths-nodlc, faith-spread-nodlc, threats-world-nodlc, threats-ping-nodlc, threats-map-nodlc, threats-join-nodlc) are skipped without
# .work/savedata-nodlc (tools/make-savedata.sh --all); the Ideology-only runs (faiths-ideo, faiths-classic, faith-spread-classic) without .work/savedata-ideo.
# The compat wave C block runs the heavy mod set from RW_HEAVY_DIR (default ~/rw-heavy), when it links this checkout; the compat wave D block runs the waved mod
# set (Combat Extended, Trader Ships, Faction Control, Empire Refactored, Rim War, World Tech Level, DPA and RimHUD) from RW_WAVED_DIR (default ~/rw-waved), likewise.
# Usage: tools/regression.sh     Env: RW_GAME_DIR (default ~/RimWorld-linux), RW_PARALLEL (games at once, default 4;
# each game takes a few GB of memory; every game also takes a shared machine-wide slot, tools/rw-slot.sh)
set -uo pipefail
root=$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)
cd "$root"
G=${RW_GAME_DIR:-$HOME/RimWorld-linux}
P=${RW_PARALLEL:-4}
# Every run the suite is bound to report (a plan that is skipped is not in it); the summary walks this list, never the log files, so a run whose launcher died before writing its log still shows.
scheduled=()
run() { # name days plan savedata [game arguments]
  local sd=$PWD/.work/savedata-reg-$1
  mkdir -p "$sd/Config"
  if ! cp "$4/Config/ModsConfig.xml" "$sd/Config/" 2>/dev/null; then
    # A plan whose folder is optional is skipped; a required one (STRICT, the compat wave C runs) leaves a failing result, so the summary cannot lose it.
    [[ -z ${STRICT:-} ]] || { scheduled+=("$1"); echo "LivingWorld:test] FAIL setup: cannot copy $4/Config/ModsConfig.xml" > "$PWD/.work/run/reg-$1.log"; }
    return 0
  fi
  scheduled+=("$1")
  while (( $(jobs -rp | wc -l) >= P )); do wait -n; done
  rm -f "$PWD/.work/run/reg-$1.log"
  RW_GAME_DIR=${GAME:-$G} RW_SAVEDATA=$sd RW_LOG=$PWD/.work/run/reg-$1.log RW_TIMEOUT=900 tools/autotest.sh "$2" "$3" "${@:5}" > "$PWD/.work/run/reg-$1.out" 2>&1 &
}
summary() { # one line per scheduled run: its result line, or "no result" when it left none (a launcher that failed before the log); fails unless every one passed
  local status=0 name line
  for name in "${scheduled[@]}"; do
    line=$(grep -ohE "LivingWorld:test\] (PASS|FAIL).*" ".work/run/reg-$name.log" 2>/dev/null | head -1 | cut -c1-240)
    printf "%-12s %s\n" "$name" "${line:-no result}"
    [[ $line == *PASS* ]] || status=1
  done
  return $status
}
mkdir -p .work/run
# Logs of plans this script no longer runs (or of manual runs) must not show as stale results.
rm -f .work/run/reg-*.log .work/run/reg-*.out
run history 1 history .work/savedata
run history-twice 1 history-twice .work/savedata
run history-limit 1 history-limit .work/savedata
run history-prelanding 1 history-prelanding .work/savedata
for mode in off on zero; do LIVINGWORLD_HL_CASE=$mode run history-start-$mode 1 history-start .work/savedata; done
RW_WINDOWED=1 run auditfix 2 auditfix .work/savedata
LIVINGWORLD_PERFLOG=file run normal 5 normal .work/savedata
# v0.4 N34: the N2/N24 abort scenario (a thrown landing marks the component, the marker survives the save and reload) only runs with this env var.
LIVINGWORLD_HISTORY_ABORT=1 run normal-abort 3 normal .work/savedata
run roadtrade 2 roadtrade .work/savedata
run traffic 3 traffic .work/savedata
run rounds 3 rounds .work/savedata
run movement 2 movement .work/savedata
run courier 3 courier .work/savedata
# The shipping default (Busy, travellers on) for the 5-day plan: every other plan is pinned to Normal with travellers off, this opts out of the pin.
LIVINGWORLD_TRAFFIC=busy run normal-busy 5 normal .work/savedata
run refugees 2 refugees .work/savedata
run demands 1 demands .work/savedata
run bandits 3 bandits .work/savedata
run settings 3 settings .work/savedata
run diplomacy 5 diplomacy .work/savedata
run fighter-gear 1 fighter-gear .work/savedata-nodlc
run fighter-gear-all 1 fighter-gear .work/savedata
run signposts 1 signposts .work/savedata
run signposts-bare 1 signposts .work/savedata-nodlc
run balance 2 balance .work/savedata
run drugs 2 drugs .work/savedata
run silent 2 silent .work/savedata
run silent-ano 2 silent-ano .work/savedata
run commshub 1 commshub .work/savedata
run commshub-nodlc 1 commshub .work/savedata-nodlc
run comms-access-dealings 1 comms-access-dealings .work/savedata
run comms-towns 1 comms-towns .work/savedata
# The radio call check clicks real Chronicle widgets, so it needs a rendered (windowed) game.
RW_WINDOWED=1 run comms-access-call 1 comms-access-call .work/savedata
run knownvoices 1 knownvoices .work/savedata
run warlord 3 warlord .work/savedata # v0.5 tiny-raid fix: WarbandChecks (a 1-pawn band from a warlord-less town crowns nobody)
# v0.5 5.2 plans (review R9): war-focus carries its own 30-day Busy/visitors config in the plan (Testing/AutoTest.cs),
# so it needs no census env here; faction-profile and frontier are staged-record plans on the harness defaults.
run war-focus 30 war-focus .work/savedata
run faction-profile 3 faction-profile .work/savedata
run why 1 why .work/savedata # 0.22 A1: the Why? button's records, letters, culling and reload (Testing/WhyChecks.cs)
run why-nodlc 1 why .work/savedata-nodlc
run side 1 side .work/savedata # 0.22 C1: choose a side (Testing/SidesChecks.cs): the letter's choice, the numbers, the gates, the step back, the end, the reload
run side-nodlc 1 side .work/savedata-nodlc
run afteryou 1 afteryou .work/savedata # 0.22 B1: the end of the colony and the ruin of a home left (Testing/AfterYouChecks.cs)
run afteryou-nodlc 1 afteryou .work/savedata-nodlc
run afteryou-last 1 afteryou .work/savedata -livingworld-afteryou=last # real homes with maps are abandoned (Testing/AfterYouChecks.Last.cs)
run afteryou-last-nodlc 1 afteryou .work/savedata-nodlc -livingworld-afteryou=last
run town-page 1 town-page .work/savedata
run rising 1 rising .work/savedata
run ruins 1 ruins .work/savedata
run survivors 3 survivors .work/savedata
run faults 6 faults .work/savedata
run mourners 3 mourners .work/savedata
run seats 2 seats .work/savedata
run oath 2 oath .work/savedata
run oath-nodlc 2 oath .work/savedata-nodlc # without Royalty nobody is sworn, friends of a house stay
run pollution 1 pollution .work/savedata
run pollution-nodlc 1 pollution .work/savedata-nodlc
run landrecovers 1 landrecovers .work/savedata
run landrecovers-nodlc 1 landrecovers .work/savedata-nodlc
run ward 2 ward .work/savedata
run taken 2 taken .work/savedata
run credits 1 credits .work/savedata
run leavers 2 leavers .work/savedata
if [[ -n ${RW_REMEMBER_DIR:-} ]]; then
  STRICT=1 LIVINGWORLD_REMEMBER=1 run homeward-remember 2 homeward "$RW_REMEMBER_DIR"
fi
run homeward 6 homeward .work/savedata
run homeward-nodlc 6 homeward .work/savedata-nodlc
run deephistory 1 deephistory .work/savedata
run bridge 3 bridge .work/savedata
run secondslot 3 secondslot .work/savedata
run agencycore 3 agencycore .work/savedata
run caravan-packing-advice 1 caravan-packing-advice .work/savedata
run frontier 3 frontier .work/savedata
run prisoners 1 prisoners .work/savedata
run ages 1 ages .work/savedata
run splits 3 splits .work/savedata
run followups 3 followups .work/savedata
run commissions 1 commissions .work/savedata
run arrivals 1 arrivals .work/savedata
run locality-odds 1 locality-odds .work/savedata
run reeve-odds 1 reeve-odds .work/savedata
# Threats to towns (specs/town-threats.md): the rules and the rate bench; the census only as a short run past the 15 free days, the ten years are tools/threats-census.sh.
run threats-world 2 threats-world .work/savedata
run threats-world-nodlc 2 threats-world .work/savedata-nodlc
LIVINGWORLD_THREATS_WORLD=big run threats-world-big 2 threats-world .work/savedata
# What the colony is told of them: letter, line, limits, words.
run threats-ping 1 threats-ping .work/savedata
run threats-ping-nodlc 1 threats-ping .work/savedata-nodlc
# The colony beside a threatened town on its own map (specs/town-threats.md, slice 2).
run threats-map 20 threats-map .work/savedata
run threats-map-nodlc 20 threats-map .work/savedata-nodlc
run threats-join 20 threats-join .work/savedata
run threats-join-nodlc 20 threats-join .work/savedata-nodlc
run threats-census 20 threats-census .work/savedata
run news 3 news .work/savedata
run notices 1 notices .work/savedata
run news-nodlc 3 news .work/savedata-nodlc
run townmaps 1 townmaps .work/savedata
run agency 3 agency .work/savedata
run markettraces 1 markettraces .work/savedata
run markettraces-lifecycle 1 markettraces-lifecycle .work/savedata
# The Reeve (specs/storyteller-reeve.md): 30 days under it and the same 30 under Cassandra; each log ends with its traders and visitors. Its saves without the mod are part of the removal gate below.
LIVINGWORLD_STORYTELLER=LW_Reeve run reeve 30 reeve .work/savedata
LIVINGWORLD_STORYTELLER=Cassandra run reeve-cassandra 30 reeve .work/savedata
[[ -d .work/savedata-core ]] && run agencycore 3 agencycore .work/savedata-core
run normal-nodlc 5 normal .work/savedata-nodlc
run normal-bio 5 normal .work/savedata-bio
run history-nodlc 1 history .work/savedata-nodlc
run history-prelanding-nodlc 1 history-prelanding .work/savedata-nodlc # without Ideology the starting colonists exist before the history
# Faiths (Ideology, D1): all DLCs, Ideology alone, none (the part must show as inert), the setting off, and classic mode.
run faiths-all 4 faiths .work/savedata
run faiths-ideo 4 faiths .work/savedata-ideo
run faiths-nodlc 4 faiths .work/savedata-nodlc
LIVINGWORLD_SETTINGS_OFF=faiths run faiths-off 4 faiths .work/savedata
LIVINGWORLD_IDEO_CLASSIC=1 run faiths-classic 4 faiths .work/savedata-ideo
# People carry the colony's ideoligion home: every rule, then the switch off, classic mode and no Ideology (nothing may happen).
LIVINGWORLD_FAITH_SPREAD_CASE=on run faith-spread 2 faith-spread .work/savedata
LIVINGWORLD_FAITH_SPREAD_CASE=off LIVINGWORLD_SETTINGS_OFF=faithSpread run faith-spread-off 2 faith-spread .work/savedata
LIVINGWORLD_FAITH_SPREAD_CASE=classic LIVINGWORLD_IDEO_CLASSIC=1 run faith-spread-classic 2 faith-spread .work/savedata-ideo
LIVINGWORLD_FAITH_SPREAD_CASE=nodlc run faith-spread-nodlc 2 faith-spread .work/savedata-nodlc
# Town maps with the faith part on (Ideology alone: the defenders carry the town's faiths) and with no DLC (D2).
run townmaps-ideo 1 townmaps .work/savedata-ideo
run townmaps-nodlc 1 townmaps .work/savedata-nodlc
# Peoples (Biotech, D4): all DLCs, Biotech alone, none (the part must show as inert), the setting off; the town maps with the defenders from a town's mix.
run xenotypes-all 4 xenotypes .work/savedata
run xenotypes-bio 4 xenotypes .work/savedata-bio
run xenotypes-nodlc 4 xenotypes .work/savedata-nodlc
LIVINGWORLD_SETTINGS_OFF=xenotypes run xenotypes-off 4 xenotypes .work/savedata
run townmaps-bio 1 townmaps .work/savedata-bio
[[ -d .work/savedata-hosp ]] && run hospitality 4 hospitality .work/savedata-hosp
[[ -d .work/savedata-hosp ]] && run commshub-hosp 1 commshub .work/savedata-hosp
[[ -d .work/savedata-hosp ]] && run knownvoices-hosp 1 knownvoices .work/savedata-hosp
[[ -d .work/savedata-sp ]] && run spaceports 4 spaceports .work/savedata-sp
[[ -d .work/savedata-hosp ]] && run compat-hosp 1 compat .work/savedata-hosp
[[ -d .work/savedata-voe && -e $G/Mods/VOE ]] && run outposts 4 outposts .work/savedata-voe
[[ -d .work/savedata-gu2 && -e $G/Mods/GiddyUp2Continued ]] && LIVINGWORLD_REQUIRE_GIDDYUP=1 run giddyup-normal 5 normal .work/savedata-gu2
# Compat wave C (specs/compat-wave-c.md): the heavy mod set (.work/testmods/README-heavy.md), only when ~/rw-heavy links this checkout (else one line says why);
# then a missing folder or mod fails the suite.
H=${RW_HEAVY_DIR:-$HOME/rw-heavy}
wavec() { # name days plan folder mods...   (the install is WAVE_DIR when set, else the heavy one)
  local miss="" h=${WAVE_DIR:-$H}
  [[ -f $4/Config/ModsConfig.xml ]] || miss="$4/Config/ModsConfig.xml"
  for m in "${@:5}"; do [[ -e $h/Mods/$m ]] || miss+=" $h/Mods/$m"; done
  if [[ -n $miss ]]; then scheduled+=("$1"); echo "LivingWorld:test] FAIL setup: missing$miss" > ".work/run/reg-$1.log"; else GAME=$h STRICT=1 run "$1" "$2" "$3" "$4"; fi
}
if [[ -e $H/Mods/VEF && $(readlink -f "$H/Mods/LivingWorld") == $(readlink -f Mods/LivingWorld) ]]; then
  K="VEF VBGE VFE-Medieval2 VFE-Classical VFE-Settlers"
  wavec gl-normal 5 normal .work/savedata-gl GeologicalLandforms
  wavec gl-compat 1 compat .work/savedata-gl GeologicalLandforms
  for p in "normal 5" "townmaps 1" "agency 3" "compat 1" "xenotypes 4"; do set -- $p; wavec kcsg-$1 $2 $1 .work/savedata-kcsg $K; done
  V="VEF VehicleFramework VVE"
  wavec vf-normal 5 normal .work/savedata-vf $V
  wavec vf-compat 1 compat .work/savedata-vf $V
  R="VEF HAR VRE-Saurid VRE-Hussar"
  for p in "normal 5" "townmaps 1" "compat 1"; do set -- $p; wavec har-$1 $2 $1 .work/savedata-har $R; done
  A="GeologicalLandforms MapPreview VEF VBGE VFE-Medieval2 VFE-Classical VFE-Settlers VFE-Empire VFE-Tribals VFE-Pirates VFE-Deserters VehicleFramework VVE VTE VEE VRE-Saurid VRE-Hussar HAR SmarterVisitors WorldTechLevel RoadsOfTheRim"
  for p in "normal 5" "townmaps 1" "agency 3" "compat 1"; do set -- $p; wavec heavy-$1 $2 $1 .work/savedata-heavy $A; done
  wavec heavy-markettraces 1 markettraces .work/savedata-heavy $A
  wavec heavy-commshub 1 commshub .work/savedata-heavy $A
  wavec heavy-knownvoices 1 knownvoices .work/savedata-heavy $A
else echo "compat wave C: $H missing or linked to another checkout, skipped"; fi
# Compat wave D (specs/compat-wave-d.md): .work/testmods/README-waved.md on RW_WAVED_DIR (default ~/rw-waved), only when it links this checkout; Rim War only for the conflict notice
# (its town maps and caravans are known to break: it is detected and warned about, not supported).
W=${RW_WAVED_DIR:-$HOME/rw-waved}
if [[ -e $W/Mods/CombatExtended && $(readlink -f "$W/Mods/LivingWorld") == $(readlink -f Mods/LivingWorld) ]]; then
  for p in "normal 5" "townmaps 1" "agency 3" "compat 1"; do set -- $p; WAVE_DIR=$W wavec ce-$1 $2 $1 .work/savedata-ce CombatExtended; done
  WAVE_DIR=$W wavec ts-townmaps 1 townmaps .work/savedata-ts TraderShips; WAVE_DIR=$W wavec ts-compat 1 compat .work/savedata-ts TraderShips
  WAVE_DIR=$W wavec fc-normal 5 normal .work/savedata-fc FactionControl
  WAVE_DIR=$W wavec er-normal 5 normal .work/savedata-er EmpireRefactored
  WAVE_DIR=$W wavec rw-compat 1 compat .work/savedata-rw RimWar
  WAVE_DIR=$W wavec wtl-compat 1 compat .work/savedata-wtl WorldTechLevel
  LIVINGWORLD_WTL_LEVEL=Medieval WAVE_DIR=$W wavec wtlcap-compat 1 compat .work/savedata-wtl WorldTechLevel
  WAVE_DIR=$W wavec perf-normal 5 normal .work/savedata-perf DPA RimHUD; WAVE_DIR=$W wavec perf-compat 1 compat .work/savedata-perf DPA RimHUD
else echo "compat wave D: $W missing or linked to another checkout, skipped"; fi
run compat 1 compat .work/savedata
run compat-nodlc 1 compat .work/savedata-nodlc
wait
# The removal gate: two runs of its own (the saves, then the loads without the mod), one after the other.
scheduled+=(removal)
rm -f .work/run/reg-removal.log
RW_GAME_DIR=$G tools/removal-check.sh > .work/run/reg-removal.out 2>&1
grep -hE "LivingWorld:test\] (PASS|FAIL)" .work/run/reg-removal.out | tail -n 1 > .work/run/reg-removal.log
summary
