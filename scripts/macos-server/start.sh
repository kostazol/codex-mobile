#!/bin/bash
set +x
set -euo pipefail
umask 077

usage() {
    printf 'Usage: %s run | status | pair <https-origin>\n' "${0##*/}"
}

fail() {
    printf '%s\n' "$@" >&2
    exit 1
}

command=${1:-}
case "$command" in
    ''|-h|--help) usage; exit 0 ;;
    run|status|ui-run|ui-devices|ui-revoke|ui-pair) [[ $# == 1 ]] || { usage >&2; exit 2; } ;;
    pair) [[ $# == 2 ]] || { usage >&2; exit 2; } ;;
    *) usage >&2; exit 2 ;;
esac

[[ $(/usr/bin/uname -s) == Darwin ]] || fail 'This package requires macOS.'
state=${CODEX_MOBILE_STATE:-"$HOME/Library/Application Support/Codex Mobile/server-state"}
port=${CODEX_MOBILE_PORT:-8790}
[[ "$state" == /* ]] || fail 'CODEX_MOBILE_STATE must be an absolute path.'
[[ "$port" =~ ^[1-9][0-9]{3,4}$ && "$port" -ge 1024 && "$port" -le 65535 && "$port" != 8787 && "$port" != 8789 ]] ||
    fail 'Choose a CODEX_MOBILE_PORT from 1024 through 65535, excluding 8787 and 8789.'

if [[ "$command" == run || "$command" == ui-run ]]; then
    (( EUID != 0 )) || fail 'Run Codex Mobile from your user Terminal without sudo.'
    if [[ "$command" == ui-run ]]; then
        # Refuse a second copy even when an existing server is not ready yet.
        if /usr/bin/nc -z -G 1 127.0.0.1 "$port" >/dev/null 2>&1; then
            fail 'This port is already in use.'
        fi
    fi
    package=$(CDPATH= cd -- "$(/usr/bin/dirname -- "${BASH_SOURCE[0]}")" && pwd -P)
    # Keep host configuration from the calling shell out of this loopback listener.
    dotnet_host=(
        /usr/bin/env -i HOME="$HOME" PATH="$PATH" TMPDIR="${TMPDIR:-/tmp}" LANG="${LANG:-en_US.UTF-8}"
        DOTNET_ADD_GLOBAL_TOOLS_TO_PATH=0
    )
    if [[ -n "${CODEX_MOBILE_PUBLIC_ORIGIN:-}" ]]; then
        dotnet_host+=("Bff__PublicOrigin=$CODEX_MOBILE_PUBLIC_ORIGIN")
    fi
    dotnet_host+=(/usr/bin/arch -arm64)
    candidates=(
        /usr/local/share/dotnet/dotnet "$HOME/.dotnet/dotnet"
        /opt/homebrew/bin/dotnet "$(command -v dotnet || :)"
    )
    if [[ -n "${CODEX_MOBILE_DOTNET:-}" ]]; then
        candidates=("$CODEX_MOBILE_DOTNET")
    fi
    dotnet=''
    for candidate in "${candidates[@]}"; do
        [[ "$candidate" == /* && -f "$candidate" && -x "$candidate" ]] || continue
        runtimes=$("${dotnet_host[@]}" "$candidate" --list-runtimes 2>/dev/null) || continue
        if /usr/bin/awk '
            $2 ~ /^10\.0\.[0-9]+$/ {
                if ($1 == "Microsoft.NETCore.App") core = 1
                if ($1 == "Microsoft.AspNetCore.App") aspnet = 1
            }
            END { exit !(core && aspnet) }
        ' <<< "$runtimes"; then
            dotnet=$candidate
            break
        fi
    done
    [[ -n "$dotnet" ]] || fail \
        'Install ASP.NET Core Runtime 10.0 Arm64 for macOS and .NET Runtime 10.0 Arm64 into the same directory.' \
        'Microsoft downloads: https://dotnet.microsoft.com/download/dotnet/10.0' \
        'For a custom installation, set CODEX_MOBILE_DOTNET to the absolute path to its dotnet executable.'

    codex_home=${CODEX_HOME:-"$HOME/.codex"}
    codex=${CODEX_MOBILE_CODEX:-}
    if [[ -z "$codex" ]]; then
        codex="$codex_home/packages/app-server-daemon/current/bin/codex"
        if [[ ! -x "$codex" ]]; then
            codex=$(command -v codex) || fail 'Set CODEX_MOBILE_CODEX to the absolute path of an installed Codex CLI.'
        fi
    fi
    [[ "$codex_home" == /* && -d "$codex_home" ]] || fail 'Choose an existing, absolute CODEX_HOME.'
    [[ "$codex" == /* && -f "$codex" && -x "$codex" ]] || fail 'CODEX_MOBILE_CODEX must name an absolute executable file.'
    cd -- "$package/runtime"
    [[ -f ./CodexMobile.Server.dll ]] || fail 'The packaged CodexMobile.Server.dll is missing.'
    printf 'Starting Codex Mobile on http://127.0.0.1:%s. Press Control-C to stop.\n' "$port"
    # Keep only bounded launcher diagnostics in the GUI's private pipe.
    if [[ "$command" == ui-run ]]; then exec >/dev/null 2>&1; fi
    exec "${dotnet_host[@]}" "$dotnet" ./CodexMobile.Server.dll \
        --Bff:DeploymentMode=Preview \
        "--Bff:Port=$port" \
        "--Bff:StateDirectory=$state" \
        "--Bff:ProtectedStateDirectories:0=$codex_home" \
        "--Bff:ProtectedStateDirectories:1=$package" \
        --Bff:HostControlEnabled=false \
        --Bff:Native:Enabled=true \
        --Bff:Native:ObservationMode=session \
        --Bff:Native:AccountMode=chatgpt \
        --Bff:Native:StartDaemon=false \
        "--Bff:Native:CodexExecutable=$codex" \
        "--Bff:Native:CodexHome=$codex_home"
fi

json_field() {
    /usr/bin/plutil -extract "$1" raw -expect "$2" -o - -- - 2>/dev/null
}

admin_request() {
    local method=$1 route=$2 file="$state/admin.json" descriptor token recorded_port
    [[ -d "$state" && -O "$state" && ! -L "$state" && -f "$file" && -O "$file" && ! -L "$file" ]] ||
        fail 'Start this Codex Mobile server and use its state directory.'
    [[ $(/usr/bin/stat -f '%Lp' "$state") == 700 && $(/usr/bin/stat -f '%Lp' "$file") == 600 ]] ||
        fail 'The local administration record is missing or its permissions are not private.'
    descriptor=$(/usr/bin/head -c 1025 "$file") || fail 'The local administration record is unreadable.'
    [[ ${#descriptor} -le 1024 ]] || fail 'The local administration record is invalid.'
    token=$(json_field token string <<< "$descriptor") || fail 'The local administration record is invalid.'
    recorded_port=$(json_field port integer <<< "$descriptor") || fail 'The local administration record is invalid.'
    [[ "$token" =~ ^[0-9a-f]{64}$ && "$recorded_port" == "$port" ]] || fail 'The local administration record does not match this server.'
    local headers="header = \"X-PC-Admin: $token\""
    if [[ "$route" == revoke ]]; then
        headers+=$'\nheader = "Content-Type: application/json"\n'
        headers+="data = \"{\\\"deviceId\\\":\\\"$device_id\\\"}\""
    fi
    # Pass the administration header on stdin so it is absent from process arguments.
    /usr/bin/curl -q --silent --show-error --noproxy '*' --proto '=http' --connect-timeout 2 --max-time 10 \
        --max-filesize 8192 --request "$method" --config - --write-out '\n%{http_code}' \
        "http://127.0.0.1:$port/internal/$route" <<< "$headers"
}

if [[ "$command" == status ]]; then
    response=$(admin_request GET readiness)
    case "${response##*$'\n'}" in
        200|503) printf '%s\n' "${response%$'\n'*}" ;;
        *) fail 'The local server did not accept the administration record.' ;;
    esac
    exit 0
fi

if [[ "$command" == ui-devices || "$command" == ui-revoke ]]; then
    if [[ "$command" == ui-devices ]]; then
        response=$(admin_request GET devices)
    else
        IFS= read -r device_id
        [[ "$device_id" =~ ^[0-9a-f]{8}-([0-9a-f]{4}-){3}[0-9a-f]{12}$ ]] || fail 'Invalid device ID.'
        response=$(admin_request POST revoke)
    fi
    [[ "${response##*$'\n'}" == 200 ]] || fail 'Device operation unavailable.'
    printf '%s\n' "${response%$'\n'*}"
    exit 0
fi

if [[ "$command" == ui-pair ]]; then
    IFS= read -r address
    origin=${address%/}
else
    origin=${2%/}
fi
origin_pattern='^https://([A-Za-z0-9][A-Za-z0-9.-]*|\[[0-9A-Fa-f:.]+\])(:[0-9]{1,5})?$'
[[ "$origin" =~ $origin_pattern ]] || fail 'Enter the trusted HTTPS origin for this Mac, without a path or credentials.'
check_origin() {
    /usr/bin/curl -q --silent --show-error --noproxy '*' --globoff --proto '=https' --connect-timeout 4 --max-time 8 \
        --max-filesize 8192 --output /dev/null --write-out '%{http_code}' "$origin/$1"
}
[[ $(check_origin healthz) == 200 && $(check_origin v1/session) == 401 ]] || fail 'Check the trusted HTTPS proxy routes for /healthz and /v1/.'
case "$(check_origin internal/readiness)" in
    403|404) ;;
    *) fail 'Block /internal/ at the HTTPS proxy before pairing.' ;;
esac

if [[ "$command" == ui-pair ]]; then
    readiness=$(admin_request GET readiness)
    report=${readiness%$'\n'*}
    [[ "${readiness##*$'\n'}" =~ ^(200|503)$ && $(json_field source string <<< "$report") == ready &&
        $(json_field storage string <<< "$report") == ready ]] || fail 'Codex is not ready.'
fi
response=$(admin_request POST pair)
[[ "${response##*$'\n'}" == 200 ]] || fail 'Could not issue a pairing code. Check ./start.sh status and the native Codex sign-in.'
secret=$(json_field secret string <<< "${response%$'\n'*}") || fail 'The server returned an invalid pairing code.'
[[ "$secret" =~ ^[A-Za-z0-9_-]{43}$ ]] || fail 'The server returned an invalid pairing code.'
if [[ "$command" == ui-pair ]]; then
    expiry=$(json_field expiresAt integer <<< "${response%$'\n'*}")
    [[ "$expiry" =~ ^[0-9]{13}$ ]] || fail 'Invalid invitation expiry.'
    printf '{"secret":"%s","expiresAt":%s}\n' "$secret" "$expiry"
    exit 0
fi
printf 'Server address: %s\nOne-use pairing code (expires in five minutes): %s\n' "$origin" "$secret"
