#!/usr/bin/env bash
set -euo pipefail

die() {
    printf '%s\n' "$*" >&2
    exit 1
}

vdf_escape() {
    local value=$1
    value=${value//\\/\\\\}
    value=${value//\"/\\\"}
    value=${value//$'\r'/\\r}
    value=${value//$'\n'/\\n}
    printf '%s' "$value"
}

mode=$1
steamcmd=${STEAMCMD:-steamcmd}
steam_user=${STEAM_USER:-}
if [[ $mode == publish ]]; then
    [[ -n $steam_user ]] || die 'Set STEAM_USER to your Steam login (make publish STEAM_USER=your_login).'
    type -P -- "$steamcmd" >/dev/null || die "Install SteamCMD or set STEAMCMD to its executable path. Executable not found: $steamcmd"
fi

dist_dir=$(CDPATH= cd -- "$2" && pwd -P)
mod_dir=$(CDPATH= cd -- "$3" && pwd -P)
vdf="$dist_dir/workshop_build_item.vdf"
id_file=About/PublishedFileId.txt
published_id=0
if [[ -e $mod_dir/$id_file ]]; then
    [[ $(<"$mod_dir/$id_file") =~ ^[[:space:]]*(0|[1-9][0-9]*)[[:space:]]*$ ]] \
        || die "$3/$id_file must contain a numeric Workshop item ID."
    published_id=${BASH_REMATCH[1]}
fi

changenote=${CHANGENOTE:-$(git log -1 --format=%s)}
{
    printf '"workshopitem"\n{\n'
    printf '\t"appid" "294100"\n\t"publishedfileid" "%s"\n' "$published_id"
    printf '\t"contentfolder" "%s"\n' "$(vdf_escape "$dist_dir/LivingWorld")"
    printf '\t"previewfile" "%s"\n' "$(vdf_escape "$mod_dir/About/Preview.png")"
    printf '\t"visibility" "0"\n\t"changenote" "%s"\n' "$(vdf_escape "$changenote")"
    if [[ $published_id == 0 ]]; then
        printf '\t"title" "Living World"\n'
    fi
    printf '}\n'
} > "$vdf"

command=("$steamcmd" +login "${steam_user:-your_steam_login}" +workshop_build_item "$vdf" +quit)
if [[ $mode == publish-dry ]]; then
    cat -- "$vdf"
    printf '%q ' "${command[@]}"
    printf '\n'
    exit 0
fi

# Keep terminal input and display the prompts live on fd 3 while capturing output in memory.
if ! {
    output=$(LC_ALL=C "${command[@]}" 2>&1 | tee >(cat) >&3)
} 3>&1; then
    die 'SteamCMD failed. See its output above.'
fi

uploaded_id=$(sed -nE 's/.*Success\.[[:space:]]+Published File ID:[[:space:]]*([1-9][0-9]*).*/\1/ip' <<< "$output" | tail -n 1)
if [[ $published_id == 0 ]]; then
    # SteamCMD also writes the assigned ID back to the VDF after a successful upload.
    if [[ -z $uploaded_id ]]; then
        uploaded_id=$(sed -nE 's/^[[:space:]]*"publishedfileid"[[:space:]]+"([1-9][0-9]*)"[[:space:]]*$/\1/p' "$vdf")
    fi
    [[ $uploaded_id =~ ^[1-9][0-9]*$ ]] || die 'SteamCMD did not report a new Workshop item ID. Check your Workshop items before retrying.'
    printf '%s\n' "$uploaded_id" > "$mod_dir/$id_file" || die "Save Workshop item ID $uploaded_id to $3/$id_file before retrying."
    printf 'Saved Workshop item ID %s to %s/%s. Commit this file for future updates.\n' "$uploaded_id" "$3" "$id_file"
elif [[ $uploaded_id != "$published_id" ]]; then
    die "SteamCMD did not report a successful upload for Workshop item $published_id."
fi
