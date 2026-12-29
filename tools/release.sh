#!/usr/bin/env bash
# Cut a release: bump modVersion, build the package from a clean export of the release commit, tag and push the
# dev repo, update the public checkout and its GitHub repo (commit, tag, push), publish a GitHub Release with the
# package attached, then upload to the Steam Workshop. Re-running after a partial run skips the git, export and
# GitHub steps already done (a draft or incomplete GitHub release is finished); the Workshop step uploads again,
# so pass --no-workshop if that upload already succeeded.
# tools/release-checklist.py runs first: a point that is MISSING or not looked at stops the release.
# The Steam change note is the ```bbcode block of docs/workshop-VERSION-news.md (or -x.y-news.md for x.y.0) when there is
# such a file, else the CHANGELOG section. GitHub always gets the CHANGELOG section.
# Usage: tools/release.sh VERSION [--dry-run] [--no-workshop] [--retag] [--built DIR]
#   VERSION       x.y.z (a leading v is accepted); must be above the current <modVersion> in About.xml
#   --retag       allow VERSION == current modVersion (the first, retroactive release)
#   --dry-run     print every step, change nothing (failed checks are reported as WOULD REFUSE); it only reads
#                 from the remotes (ls-remote, gh release view) and runs the leak check in a temporary folder
#   --no-workshop skip the Workshop upload
#   --built DIR   take the DLL out of the checkout DIR, where it was built and tested, instead of building it again;
#                 refused when the mod's folder there is not the one of the release commit
# Environment: PUBLIC_DIR (checkout of the public repo, default ../LivingWorld-public),
#              PUBLIC_REPO (GitHub owner/name, default UrekD/LivingWorld), STEAM_USER/STEAMCMD (see `make publish`),
#              RIMWORLD_DIR (the game install, see tools/rimworld-dir.sh).
set -euo pipefail
cd "$(dirname "$0")/.."

PUBLIC_DIR=${PUBLIC_DIR:-../LivingWorld-public}
PUBLIC_REPO=${PUBLIC_REPO:-UrekD/LivingWorld}
ABOUT=Mods/LivingWorld/About/About.xml
version= dry=0 workshop=1 retag=0 built=
while (( $# )); do
  a=$1; shift
  case $a in
    --dry-run) dry=1 ;;
    --no-workshop) workshop=0 ;;
    --retag) retag=1 ;;
    --built) built=${1:?--built needs a checkout}; shift ;;
    -h|--help) sed -n '2,20p' "$0"; exit 0 ;;
    -*) echo "unknown option: $a" >&2; exit 2 ;;
    *) [[ -z $version ]] || { echo "only one VERSION allowed" >&2; exit 2; }; version=${a#v} ;;
  esac
done
[[ $version =~ ^[0-9]+\.[0-9]+\.[0-9]+$ ]] || { echo "usage: tools/release.sh x.y.z [--dry-run] [--no-workshop] [--retag] [--built DIR]" >&2; exit 2; }
tag=v$version
prefix=; (( dry )) && prefix='[dry-run] '

step() { printf '\n%s==> %s\n' "$prefix" "$*"; }
note() { printf '    %s\n' "$*"; }
die() { printf 'release stopped: %s\n' "$*" >&2; exit 1; }
# Run a state-changing command, or only print it under --dry-run.
act() { printf '    $ %s\n' "$*"; (( dry )) || "$@"; }

tmpdirs=()
cleanup() { (( ${#tmpdirs[@]} )) && rm -rf -- "${tmpdirs[@]}"; return 0; }
trap cleanup EXIT

# Commit a tag points to on the remote of repo $1 (empty if the tag is not there); fails if the remote is unreachable.
remote_tag_commit() {
  local out peeled plain
  out=$(git -C "$1" ls-remote --tags origin "refs/tags/$2" "refs/tags/$2^{}") || return 1
  peeled=$(awk '$2 ~ /\^\{\}$/ { print $1 }' <<< "$out")
  plain=$(awk '$2 !~ /\^\{\}$/ { print $1 }' <<< "$out")
  printf '%s' "${peeled:-$plain}"
}

# --- inputs -------------------------------------------------------------------------------------------------
about_tags=$(grep -c '<modVersion>' "$ABOUT" || true)
current=$(sed -nE 's#.*<modVersion>[[:space:]]*([0-9]+\.[0-9]+\.[0-9]+)[[:space:]]*</modVersion>.*#\1#p' "$ABOUT" | head -n 1)

# CHANGELOG section for $version: no heading, no leading/trailing blank lines, no link-reference footer.
changelog_section() {
  awk -v v="$version" '
    BEGIN { vre = v; gsub(/\./, "\\.", vre) }
    /^## / { if (on) exit; on = ($0 ~ "^## \\[" vre "\\]"); next }
    on && /^\[[^]]+\]: / { exit }
    on { if (!started && $0 ~ /^[[:space:]]*$/) next; started = 1; print }' CHANGELOG.md
}
# Steam Workshop BBCode for a CHANGELOG section on stdin: "### X" -> [b]X[/b], "- " items -> [list][*], real newlines.
workshop_note() {
  awk '
    function flush() { if (item != "") { print "[*]" item; item = "" } }
    function close_list() { flush(); if (inlist) { print "[/list]"; inlist = 0 } }
    /^[[:space:]]*$/ { close_list(); print ""; next }
    /^### / { close_list(); sub(/^### +/, ""); print "[b]" $0 "[/b]"; next }
    /^- / { flush(); if (!inlist) { print "[list]"; inlist = 1 } sub(/^- +/, ""); item = $0; next }
    inlist && /^[[:space:]]+[^[:space:]]/ { sub(/^[[:space:]]+/, ""); item = item " " $0; next }
    { close_list(); print }
    END { close_list() }' \
  | sed -E '
      s/\*\*([^*]+)\*\*/[b]\1[\/b]/g
      s/`([^`]*)`/\1/g
      s/\[([^]]+)\]\((https?:[^)]+)\)/[url=\2]\1[\/url]/g' \
  | steam_plain \
  | cat -s
}
# The upload script's file format takes no backslash and no straight quote.
steam_plain() { tr '\\' '/' | sed -E 's/(^|[[:space:]([{])"/\1“/g; s/"/”/g'; }
notes=$(changelog_section 2>/dev/null || true)

# The Steam change note: the text written for the players if there is one, else the CHANGELOG section.
steam_limit=8000   # bytes, with the closing zero: the text itself must stay below
news=
for f in "docs/workshop-$version-news.md" "docs/workshop-${version%.0}-news.md"; do
  [[ ! -f $f ]] || { news=$f; break; }
done
if [[ -n $news ]]; then
  wsource=$news
  wnote=$(awk '/^```bbcode[[:space:]]*$/ { on = 1; next } on && /^```/ { exit } on' "$news" | steam_plain)
else
  wsource="the CHANGELOG section for $version"
  wnote=$(workshop_note <<< "$notes")
fi
wsize=$(printf '%s' "$wnote" | wc -c)

# --- checks -------------------------------------------------------------------------------------------------
step "Checking preconditions for $tag (current modVersion: ${current:-none})"
problems=()
head_subject=$(git log -1 --format=%s)
resume=0; [[ $head_subject == "Release $tag" && $current == "$version" ]] && resume=1
will_commit=1; [[ $current == "$version" ]] && will_commit=0

# Changelog, descriptions, roadmap, pictures, proof of the tests (docs/RELEASE-CHECKLIST.md). A resumed run passed it before.
if (( ! resume )) && ! python3 tools/release-checklist.py "$version"; then
  (( dry )) || die "the release checklist is not done; repair or confirm the points above"
  problems+=("the release checklist is not done (see above)")
fi

[[ $(git branch --show-current) == main ]] || problems+=("not on main (on '$(git branch --show-current)')")
[[ -z $(git status --porcelain --untracked-files=no) ]] || problems+=("tracked files have uncommitted changes")
if remote_main=$(git ls-remote origin refs/heads/main 2>/dev/null | cut -f1) && [[ -n $remote_main ]]; then
  if [[ $(git rev-parse HEAD) != "$remote_main" ]]; then
    # A previous run may have committed "Release vX" locally without pushing it: exactly one commit above origin/main.
    (( resume )) && [[ $(git rev-parse HEAD^) == "$remote_main" ]] \
      || problems+=("main is not equal to origin/main (push first; a resume needs HEAD^ == origin/main)")
  fi
else
  problems+=("cannot read origin/main")
fi
if [[ -z $current ]]; then
  (( about_tags == 0 )) || problems+=("$ABOUT has a <modVersion> that is not x.y.z (or is split over lines); fix it by hand")
  grep -q '<packageId>.*</packageId>' "$ABOUT" || problems+=("$ABOUT has no one-line <packageId> to insert <modVersion> after")
elif (( about_tags != 1 )); then
  problems+=("$ABOUT has $about_tags <modVersion> elements, expected 1")
fi
if (( ! resume )); then
  if [[ -z $current ]]; then
    :   # no version yet: anything valid is above it
  elif [[ $current == "$version" ]]; then
    (( retag )) || problems+=("VERSION equals the current modVersion; pass --retag for a retroactive release")
  elif [[ $(printf '%s\n%s\n' "$current" "$version" | sort -V | tail -n 1) != "$version" ]]; then
    problems+=("VERSION $version is not above the current modVersion $current")
  fi
fi
[[ -n ${notes//[[:space:]]/} ]] || problems+=("CHANGELOG.md has no section '## [$version]' with content")
if (( workshop )); then
  [[ -n ${wnote//[[:space:]]/} ]] || problems+=("the Steam change note from $wsource is empty")
  (( wsize < steam_limit )) || problems+=("the Steam change note from $wsource has $wsize bytes, Steam takes $(( steam_limit - 1 ))")
fi

# The tag must not exist anywhere on another commit than the release commit (HEAD, or HEAD once resumed/unchanged).
if git rev-parse -q --verify "refs/tags/$tag" >/dev/null; then
  { (( resume )) || (( ! will_commit )); } && [[ $(git rev-parse "$tag^{commit}") == "$(git rev-parse HEAD)" ]] \
    || problems+=("tag $tag already exists locally on another commit")
fi
if remote_tag=$(remote_tag_commit . "$tag"); then
  [[ -z $remote_tag ]] || { { (( resume )) || (( ! will_commit )); } && [[ $remote_tag == "$(git rev-parse HEAD)" ]]; } \
    || problems+=("tag $tag already exists on origin on another commit")
else
  problems+=("cannot list tags on origin")
fi

# Tools and credentials, so the run does not fail halfway.
if ! command -v gh >/dev/null; then
  problems+=("gh is not installed")
elif ! gh auth status --hostname github.com >/dev/null 2>&1; then
  problems+=("gh is not logged in (gh auth login)")
fi
if (( workshop )); then
  if [[ -z ${STEAMCMD:-} ]] && ! command -v steamcmd >/dev/null && ! command -v docker >/dev/null; then
    problems+=("no SteamCMD: install Docker or SteamCMD, or pass --no-workshop")
  fi
  if [[ -z ${STEAM_USER:-} ]] && ! grep -qE '^STEAM_USER=.+' .publish.local 2>/dev/null; then
    problems+=("no Steam login: set STEAM_USER or .publish.local, or pass --no-workshop")
  fi
  [[ -f Mods/LivingWorld/About/Preview.png ]] || problems+=("Mods/LivingWorld/About/Preview.png is missing")
fi
rimworld=$(tools/rimworld-dir.sh 2>/dev/null || true)
[[ -n $rimworld ]] || problems+=("no RimWorld install found for the build (set RIMWORLD_DIR)")
[[ -x tools/export-public.sh ]] || problems+=("tools/export-public.sh is missing: releases are cut from the dev repo, not from the public export")

# The tested DLL: from the very sources that are released.
if [[ -n $built ]]; then
  built_dll=$built/Mods/LivingWorld/Assemblies/LivingWorld.dll
  if [[ ! -f $built_dll ]] || ! built_commit=$(git -C "$built" rev-parse HEAD 2>/dev/null); then
    problems+=("--built $built is no checkout with a built DLL")
  elif [[ -n $(git -C "$built" status --porcelain --untracked-files=no) ]]; then
    problems+=("--built $built has uncommitted tracked changes")
  elif ! git diff --quiet "$built_commit" HEAD -- Mods/LivingWorld; then
    problems+=("the mod's folder has changed since ${built_commit:0:8}, the commit in $built")
  elif [[ -n $(find "$built/Mods/LivingWorld/Source" -name '*.cs' -newer "$built_dll" -not -path '*/obj/*' -print -quit) ]]; then
    problems+=("the DLL in $built is older than its sources")
  else
    note "DLL of ${built_commit:0:8}: sha256 $(sha256sum "$built_dll" | cut -d' ' -f1)"
  fi
fi

# The public checkout: the exact public repo, on main, clean, and level with its remote.
if [[ -d $PUBLIC_DIR/.git ]]; then
  pub_url=$(git -C "$PUBLIC_DIR" remote get-url origin 2>/dev/null || true)
  pub_slug=$(sed -E 's#/$##; s#\.git$##; s#^.*github\.com[:/]([^/:]+/[^/]+)$#\1#' <<< "$pub_url")
  [[ $pub_url == *github.com* && ${pub_slug,,} == "${PUBLIC_REPO,,}" ]] \
    || problems+=("$PUBLIC_DIR origin is '$pub_url', expected github.com/$PUBLIC_REPO")
  [[ $(git -C "$PUBLIC_DIR" branch --show-current) == main ]] || problems+=("$PUBLIC_DIR is not on main")
  [[ -z $(git -C "$PUBLIC_DIR" status --porcelain --untracked-files=no) ]] || problems+=("$PUBLIC_DIR has uncommitted tracked changes")
  if pub_remote=$(git -C "$PUBLIC_DIR" ls-remote origin refs/heads/main 2>/dev/null | cut -f1) && [[ -n $pub_remote ]]; then
    pub_head=$(git -C "$PUBLIC_DIR" rev-parse HEAD)
    if [[ $pub_head != "$pub_remote" ]]; then
      # Ahead of origin is only expected after a run that stopped before the public push: exactly the
      # "Release $tag" commit on top of origin/main.
      [[ $(git -C "$PUBLIC_DIR" log -1 --format=%s) == "Release $tag" \
        && $(git -C "$PUBLIC_DIR" rev-parse -q --verify HEAD^ 2>/dev/null) == "$pub_remote" ]] \
        || problems+=("$PUBLIC_DIR main is not level with its origin/main (behind, diverged or ahead): pull or push first")
    fi
  else
    problems+=("cannot read origin/main of $PUBLIC_DIR")
  fi
  # A local public tag on another commit than HEAD would only be caught at step 4, after the dev push.
  if git -C "$PUBLIC_DIR" rev-parse -q --verify "refs/tags/$tag" >/dev/null \
    && [[ $(git -C "$PUBLIC_DIR" rev-parse "$tag^{commit}") != "$(git -C "$PUBLIC_DIR" rev-parse HEAD)" ]]; then
    problems+=("tag $tag already exists locally in $PUBLIC_DIR on another commit than its HEAD")
  fi
  if pub_tag=$(remote_tag_commit "$PUBLIC_DIR" "$tag"); then
    [[ -z $pub_tag || $pub_tag == "$(git -C "$PUBLIC_DIR" rev-parse HEAD)" ]] \
      || problems+=("tag $tag already exists on the public remote on another commit")
  else
    problems+=("cannot list tags on the public remote")
  fi
else
  problems+=("public checkout not found at $PUBLIC_DIR (set PUBLIC_DIR)")
fi

# Leak check on the commit that will be released, before anything is committed, tagged or pushed. The export
# changes nothing but About.xml's modVersion between this commit and the release commit.
if [[ -x tools/export-public.sh && -z $(git status --porcelain --untracked-files=no) ]]; then
  leak_tmp=$(mktemp -d); tmpdirs+=("$leak_tmp")
  if leak_out=$(tools/export-public.sh "$leak_tmp" 2>&1); then
    note "leak check: $(tail -n 1 <<< "$leak_out")"
  else
    sed 's/^/    | /' <<< "$leak_out" >&2
    problems+=("export leak check failed (see above)")
  fi
else
  note "leak check skipped (tracked tree not clean)"
fi

if (( ${#problems[@]} )); then
  for p in "${problems[@]}"; do
    if (( dry )); then note "WOULD REFUSE: $p"; else printf 'refused: %s\n' "$p" >&2; fi
  done
  (( dry )) || exit 1
else
  note "ok"
fi
(( resume )) && note "resuming: 'Release $tag' is already committed"

# --- 1. version ---------------------------------------------------------------------------------------------
step "Set modVersion $version in $ABOUT"
if [[ $current == "$version" ]]; then
  note "already $version, nothing to commit"
else
  if [[ -n $current ]]; then
    act sed -i -E "s#<modVersion>[^<]*</modVersion>#<modVersion>$version</modVersion>#" "$ABOUT"
  else
    act sed -i -E "s#^([[:space:]]*)(<packageId>.*</packageId>)#\1\2\n\1<modVersion>$version</modVersion>#" "$ABOUT"
  fi
  act git add "$ABOUT"
  act git commit -q -m "Release $tag"
fi

# --- 2. package ---------------------------------------------------------------------------------------------
step "Build the package from a clean export of the release commit"
dist=${DIST_DIR:-$PWD/dist}
asset=LivingWorld-$tag.zip
rel_dir=$dist/release
stage=$rel_dir/stage-$tag
if (( dry )); then
  note "would run: git archive HEAD into a temporary folder; make dist there  ->  $stage/LivingWorld.zip"
  [[ -z $built ]] || note "with the DLL of $built, which make then does not build again"
  note "then check the packaged modVersion is $version and copy to $rel_dir/$asset (+ $asset.sha256)"
else
  exp=$(mktemp -d); tmpdirs+=("$exp")
  git archive HEAD | tar -x -C "$exp"
  rm -rf -- "$stage"; mkdir -p -- "$stage"
  if [[ -n $built ]]; then
    mkdir -p "$exp/Mods/LivingWorld/Assemblies"
    cp "$built_dll" "$exp/Mods/LivingWorld/Assemblies/"   # newer than every source, so make leaves it alone
  fi
  make -C "$exp" dist DIST_DIR="$stage" RIMWORLD_DIR="$rimworld"
  [[ -z $built ]] || cmp "$built_dll" "$stage/LivingWorld/Assemblies/LivingWorld.dll" || die "the package does not carry the DLL of $built"
  grep -q "<modVersion>$version</modVersion>" "$stage/LivingWorld/About/About.xml" \
    || die "the built package does not carry modVersion $version"
  cp -f "$stage/LivingWorld.zip" "$rel_dir/$asset"
  (cd "$rel_dir" && sha256sum "$asset" > "$asset.sha256")
  note "$rel_dir/$asset  $(cut -c1-16 "$rel_dir/$asset.sha256")..."
fi

# --- 3. dev repo tag and push -------------------------------------------------------------------------------
step "Tag $tag and push the dev repo"
if git rev-parse -q --verify "refs/tags/$tag" >/dev/null; then
  if [[ $(git rev-parse "$tag^{commit}") == "$(git rev-parse HEAD)" ]]; then
    note "tag $tag already on HEAD"
  elif (( dry )); then
    note "WOULD STOP: tag $tag exists on a different commit than HEAD"
  else
    die "tag $tag exists on a different commit than HEAD"
  fi
else
  act git tag -a "$tag" -m "Living World $tag"
fi
act git push origin main
act git push origin "refs/tags/$tag"

# --- 4. public repo -----------------------------------------------------------------------------------------
step "Export to the public checkout $PUBLIC_DIR"
if (( dry )); then
  note "would run: tools/export-public.sh $PUBLIC_DIR (leak check again); commit 'Release $tag'; tag $tag; push main and tag"
else
  tools/export-public.sh "$PUBLIC_DIR"
  git -C "$PUBLIC_DIR" add -A
  if git -C "$PUBLIC_DIR" diff --cached --quiet; then
    note "public tree already up to date, nothing to commit"
  else
    git -C "$PUBLIC_DIR" commit -q -m "Release $tag"
  fi
  if git -C "$PUBLIC_DIR" rev-parse -q --verify "refs/tags/$tag" >/dev/null; then
    [[ $(git -C "$PUBLIC_DIR" rev-parse "$tag^{commit}") == "$(git -C "$PUBLIC_DIR" rev-parse HEAD)" ]] \
      || die "tag $tag exists in $PUBLIC_DIR on a different commit than its HEAD"
    note "tag $tag already on the public HEAD"
  else
    git -C "$PUBLIC_DIR" tag -a "$tag" -m "Living World $tag"
  fi
  git -C "$PUBLIC_DIR" push origin main
  git -C "$PUBLIC_DIR" push origin "refs/tags/$tag"
fi

# --- 5. GitHub release --------------------------------------------------------------------------------------
step "GitHub release $tag on $PUBLIC_REPO"
# "<isDraft>\t<asset names>" of an existing release; empty if there is none (or gh cannot tell).
rel_info=$(gh release view "$tag" -R "$PUBLIC_REPO" --json isDraft,assets \
  --jq '[.isDraft, ([.assets[].name] | join(" "))] | @tsv' 2>/dev/null || true)
if [[ -n $rel_info ]]; then
  is_draft=${rel_info%%$'\t'*}; have_assets=" ${rel_info#*$'\t'} "
  if [[ $is_draft == true || $have_assets != *" $asset "* || $have_assets != *" $asset.sha256 "* ]]; then
    note "release $tag exists but is incomplete (draft: $is_draft; assets:${have_assets}): finishing it"
    act gh release upload "$tag" -R "$PUBLIC_REPO" --clobber "$rel_dir/$asset" "$rel_dir/$asset.sha256"
    [[ $is_draft != true ]] || act gh release edit "$tag" -R "$PUBLIC_REPO" --draft=false
  else
    note "release $tag already published with its assets, skipping"
  fi
else
  notes_file=$(mktemp); tmpdirs+=("$notes_file"); printf '%s\n' "$notes" > "$notes_file"
  note "notes (from CHANGELOG.md):"; sed 's/^/      | /' "$notes_file"
  act gh release create "$tag" -R "$PUBLIC_REPO" --verify-tag --title "Living World $tag" --notes-file "$notes_file" \
    "$rel_dir/$asset" "$rel_dir/$asset.sha256"
fi

# --- 6. Workshop --------------------------------------------------------------------------------------------
step "Steam Workshop"
if (( workshop )); then
  note "change note (Steam BBCode, from $wsource, $wsize of at most $(( steam_limit - 1 )) bytes):"; sed 's/^/      | /' <<< "$wnote"
  if (( dry )); then
    note "would run: MOD_NAME=LivingWorld CHANGENOTE=<note> tools/publish-workshop.sh publish $stage Mods/LivingWorld"
  else
    MOD_NAME=LivingWorld MOD_TITLE='Living World' CHANGENOTE=$wnote \
      tools/publish-workshop.sh publish "$stage" Mods/LivingWorld
  fi
else
  note "skipped (--no-workshop)"
fi

step "Done: $tag"
