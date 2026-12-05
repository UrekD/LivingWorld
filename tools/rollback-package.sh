#!/usr/bin/env bash
# Fetch a released package from GitHub into dist/rollback/vX.Y.Z/ so an older version can be put back on the
# Workshop. Uploads nothing. Usage: tools/rollback-package.sh VERSION   (x.y.z, a leading v is accepted)
# Environment: PUBLIC_REPO (default UrekD/LivingWorld).
set -euo pipefail
cd "$(dirname "$0")/.."
version=${1:?usage: tools/rollback-package.sh VERSION}; version=${version#v}
[[ $version =~ ^[0-9]+\.[0-9]+\.[0-9]+$ ]] || { echo "VERSION must look like 1.2.3" >&2; exit 2; }
repo=${PUBLIC_REPO:-UrekD/LivingWorld}
tag=v$version asset=LivingWorld-v$version.zip
out=dist/rollback/$tag

rm -rf -- "$out"; mkdir -p -- "$out"
gh release download "$tag" -R "$repo" -D "$out" -p "$asset" -p "$asset.sha256"
(cd "$out" && sha256sum -c "$asset.sha256")
python3 -I -m zipfile -e "$out/$asset" "$out"
[[ -f $out/LivingWorld/About/About.xml && -f $out/LivingWorld/Assemblies/LivingWorld.dll ]] \
  || { echo "package $asset is incomplete" >&2; exit 1; }
echo "fetched $tag into $out (checksum ok)"
echo
echo "To put it back on the Workshop (nothing was uploaded; run from the repo root):"
echo "  MOD_NAME=LivingWorld MOD_TITLE='Living World' CHANGENOTE='Rollback to $tag' \\"
echo "    tools/publish-workshop.sh publish $out Mods/LivingWorld"
echo "Note: this also uploads the current docs/workshop-description.bbcode, replacing the Workshop description."
echo "(add STEAM_USER=... if no .publish.local; use 'publish-dry' instead of 'publish' to preview)"
