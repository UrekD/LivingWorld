#!/usr/bin/env bash
# Self-test of the seeds and the summary of tools/threats-census.sh, with a stub autotest and no game: three worlds of their own that keep to the goals pass; a seed named twice, a run with
# no summary or with two, a summary of another seed, a loss just over 5 % and two letters on a day must each fail. CENSUS_SH names another version of the script.
set -uo pipefail
root=$(cd "$(dirname "${BASH_SOURCE[0]}")/.." && pwd)
mkdir -p "$root/.work/tmp"; tmp=$(mktemp -d "$root/.work/tmp/census-selftest.XXXXXX") || exit 2
trap 'rm -rf "$tmp"' EXIT
mkdir -p "$tmp/tools" "$tmp/data/Config"
touch "$tmp/data/Config/ModsConfig.xml"
cp "${CENSUS_SH:-$root/tools/threats-census.sh}" "$tmp/tools/threats-census.sh"
# The seed says what the stub writes for it.
cat > "$tmp/tools/autotest.sh" <<'STUB'
#!/usr/bin/env bash
told=$LIVINGWORLD_SEED share=1.25 most=1
[[ $told == other ]] && told=good-a
[[ $told == over ]] && share=5.0003
[[ $told == twice ]] && most=2
line="[LivingWorld:threats-census] tick=1 summary seed=$told towns=110 days=600 near=18 near.Manhunters=9 near.Insects=6 near.Mechanoids=3 far=0 far.Manhunters=0 far.Insects=0 far.Mechanoids=0"
line+=" won=12 lost=6 attacked=0 dropped=0 letters=9 lines=1 lettersaday=$most intime=3 nearaday=2 nearintime=11 neartowns=4.00 nearfree=3.50 refused=none mostlost=$share mostlostby=year1:faction3:people900"
: > "$RW_LOG"
[[ $told == none ]] || echo "$line" >> "$RW_LOG"
[[ $told != two ]] || echo "$line" >> "$RW_LOG"
STUB
chmod +x "$tmp/tools/autotest.sh"
status=0
expect() { # name exit-code text seeds
  local out code
  out=$(LW_CENSUS_SEEDS=$4 LW_CENSUS_MODS=$tmp/data "$tmp/tools/threats-census.sh" 600 normal 2>&1); code=$?
  if [[ $code == "$2" && $out == *"$3"* ]]; then echo "ok   $1"; else echo "FAIL $1: exit $code, wanted $2 with '$3':"; echo "$out"; status=1; fi
}
expect "three worlds" 0 "goals met" "good-a good-b good-c"
expect "a seed named twice" 1 "named twice: good-a" "good-a good-a good-a"
expect "no summary" 1 "3 of 4 worlds have a summary" "good-a good-b good-c none"
expect "two summaries" 1 "3 of 4 worlds have a summary" "good-a good-b good-c two"
expect "another seed's summary" 1 "is of seed good-a" "good-a good-b good-c other"
expect "a loss just over the limit" 1 "lost 5.0003 % of its people" "good-a good-b over"
expect "the letters" 0 "letters/year=0.90 intime=3/9 lines=1 mostaday=1 nearintime=11/18 nearmostaday=2" "good-a good-b good-c"
expect "two letters on a day" 1 "seed twice: 2 letters on one day" "good-a good-b twice"
exit "$status"
