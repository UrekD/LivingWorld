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

# Multi-line text (change note, description): Steam shows "\n" literally, and SteamCMD's VDF parser processes no
# escapes, so a raw " would end the string. Keep the newlines, turn " into typographic quotes (opening at the start
# or after whitespace or an opening bracket) and a backslash into /.
vdf_escape_text() {
    local value=$1
    value=${value//$'\r'/}
    value=${value//\\//}
    value=$(sed -E 's/(^|[[:space:]([{])"/\1“/g; s/"/”/g' <<< "$value")
    value=${value%$'\n'}
    printf '%s' "$value"
}

mode=$1
steam_user=${STEAM_USER:-}
local_conf=.publish.local   # gitignored; holds STEAM_USER only, never a password
docker_image=steamcmd/steamcmd:latest
docker_volume=rimworld-steamcmd-config   # SteamCMD keeps its login in Steam/config; this volume keeps it between runs (shared by the mods)
mod_name=${MOD_NAME:?MOD_NAME (the mod folder and DLL name) is required}
mod_title=${MOD_TITLE:-$mod_name}

# SteamCMD: STEAMCMD if set, else a working native steamcmd, else Docker (no 32-bit system libraries needed).
runner=
if [[ -n ${STEAMCMD:-} ]]; then
    runner=native steamcmd=$STEAMCMD
elif type -P steamcmd >/dev/null && steamcmd +quit >/dev/null 2>&1; then
    runner=native steamcmd=steamcmd
elif type -P docker >/dev/null; then
    runner=docker
fi

if [[ $mode == publish ]]; then
    [[ -n $runner ]] || die 'No SteamCMD found: install Docker, or SteamCMD (set STEAMCMD=/path/to/steamcmd.sh).'
    [[ $runner != native ]] || type -P -- "$steamcmd" >/dev/null || [[ -x $steamcmd ]] || die "SteamCMD not found: $steamcmd"
    if [[ -z $steam_user && -f $local_conf ]]; then
        steam_user=$(sed -nE 's/^STEAM_USER=(.+)$/\1/p' "$local_conf" | tail -n 1)
    fi
    if [[ -z $steam_user ]]; then
        [[ -t 0 ]] || die 'Set STEAM_USER to your Steam login (make publish STEAM_USER=your_login).'
        read -r -p 'Steam login name: ' steam_user
        [[ -n $steam_user ]] || die 'No Steam login given.'
        read -r -p "Remember it in $local_conf (login name only)? [Y/n] " answer
        [[ $answer =~ ^[Nn] ]] || printf 'STEAM_USER=%s\n' "$steam_user" > "$local_conf"
    fi
    if [[ -n $(git status --porcelain --untracked-files=no) ]]; then
        printf 'Warning: the working tree has uncommitted changes; they will be uploaded.\n' >&2
        if [[ -t 0 ]]; then
            read -r -p 'Upload anyway? [y/N] ' answer
            [[ $answer =~ ^[Yy] ]] || die 'Cancelled.'
        fi
    fi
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

[[ -f $dist_dir/$mod_name/About/About.xml && -f $dist_dir/$mod_name/Assemblies/$mod_name.dll ]] \
    || die "The package in $dist_dir/$mod_name is incomplete (About/About.xml, Assemblies/$mod_name.dll)."
[[ -f $mod_dir/About/Preview.png ]] || die "Missing $3/About/Preview.png."
(( $(stat -c %s "$mod_dir/About/Preview.png") < 1048576 )) || die 'About/Preview.png must be under 1 MB.'

# Paths SteamCMD sees: the host paths, or the Docker mounts.
content_path=$dist_dir/$mod_name preview_path=$mod_dir/About/Preview.png vdf_arg=$vdf
if [[ $runner == docker ]]; then
    content_path=/dist/$mod_name preview_path=/mod/About/Preview.png vdf_arg=/dist/workshop_build_item.vdf
fi
rm -f -- "$vdf"   # SteamCMD in Docker rewrites it as root; replace it rather than write through
changenote=${CHANGENOTE:-$(git log -1 --format=%s)}
{
    printf '"workshopitem"\n{\n'
    printf '\t"appid" "294100"\n\t"publishedfileid" "%s"\n' "$published_id"
    printf '\t"contentfolder" "%s"\n' "$(vdf_escape "$content_path")"
    printf '\t"previewfile" "%s"\n' "$(vdf_escape "$preview_path")"
    printf '\t"visibility" "0"\n\t"changenote" "%s"\n' "$(vdf_escape_text "$changenote")"
    description_file=$(git rev-parse --show-toplevel)/docs/workshop-description.bbcode
    if [[ -f $description_file ]]; then
        printf '\t"description" "%s"\n' "$(vdf_escape_text "$(<"$description_file")")"
    fi
    if [[ $published_id == 0 ]]; then
        printf '\t"title" "%s"\n' "$(vdf_escape "$mod_title")"
    fi
    printf '}\n'
} > "$vdf"

steam_args=(+login "${steam_user:-your_steam_login}" +workshop_build_item "$vdf_arg" +quit)
if [[ $runner == docker ]]; then
    tty=-i; [[ -t 0 ]] && tty=-it
    # Docker's default seccomp filter blocks the 32-bit socketcall SteamCMD uses (CreateBoundSocket error 38),
    # so this one container runs unconfined.
    command=(docker run --rm "$tty" --security-opt seccomp=unconfined -v "$docker_volume:/root/.local/share/Steam/config" -v "$dist_dir:/dist" -v "$mod_dir/About:/mod/About:ro" "$docker_image" "${steam_args[@]}")
else
    command=("${steamcmd:-steamcmd}" "${steam_args[@]}")
fi
if [[ $mode == publish-dry ]]; then
    cat -- "$vdf"
    printf '%q ' "${command[@]}"
    printf '\n'
    exit 0
fi

hint() {
    if grep -qiE 'access ?denied|k_EResultAccessDenied|Failed to update workshop item' <<< "${output:-}"; then
        printf 'Hint: accept the Steam Workshop agreement (https://steamcommunity.com/sharedfiles/workshoplegalagreement) and make sure this account owns RimWorld.\\n' >&2
    elif grep -qiE 'Invalid Password|InvalidPassword|RateLimit|Two-factor|Steam Guard' <<< "${output:-}"; then
        printf 'Hint: login failed; check the password and Steam Guard code, wait a few minutes if rate-limited, then retry.\\n' >&2
    fi
}
printf 'SteamCMD will ask for your password and Steam Guard code; the login is cached for later runs.\n'
# Keep terminal input and display the prompts live on fd 3 while capturing output in memory.
if ! {
    output=$(LC_ALL=C "${command[@]}" 2>&1 | tee >(cat) >&3)
} 3>&1; then
    hint
    die 'SteamCMD failed. See its output above.'
fi

# Drop colour codes and carriage returns (a TTY run) before matching SteamCMD's messages.
output=$(sed -E $'s/\x1b\\[[0-9;]*[A-Za-z]//g; s/\r//g' <<< "$output")
uploaded_id=$(sed -nE 's/.*Success\.[[:space:]]+Published File ID:[[:space:]]*([1-9][0-9]*).*/\1/ip' <<< "$output" | tail -n 1)
if [[ $published_id == 0 ]]; then
    # SteamCMD also writes the assigned ID back to the VDF after a successful upload.
    if [[ -z $uploaded_id ]]; then
        uploaded_id=$(sed -nE 's/^[[:space:]]*"publishedfileid"[[:space:]]+"([1-9][0-9]*)"[[:space:]]*$/\1/p' "$vdf")
    fi
    [[ $uploaded_id =~ ^[1-9][0-9]*$ ]] || die 'SteamCMD did not report a new Workshop item ID. Check your Workshop items before retrying.'
    printf '%s\n' "$uploaded_id" > "$mod_dir/$id_file" || die "Save Workshop item ID $uploaded_id to $3/$id_file before retrying."
    printf 'Saved Workshop item ID %s to %s/%s. Commit this file for future updates.\n' "$uploaded_id" "$3" "$id_file"
elif [[ $uploaded_id != "$published_id" ]] && ! grep -qE 'Committing update\.\.\.[[:space:]]*Success' <<< "$output"; then
    # An update reports "Committing update...Success." without repeating the item ID.
    hint
    die "SteamCMD did not report a successful upload for Workshop item $published_id."
fi
printf 'Uploaded Workshop item %s.\n' "${uploaded_id:-$published_id}"
