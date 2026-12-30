#!/usr/bin/env bash
set -euo pipefail
root="$(cd "$(dirname "$0")/.." && pwd)"
tools="${CODEX_MOBILE_TOOLS:-$root/.tools}"
command="${1:-doctor}"
if [ "$#" -gt 0 ]; then shift; fi
read -r platform version url checksum < <(awk '$1 == "linux" {print}' "$root/scripts/node-bootstrap.lock")
node_bin="$tools/node/$version/bin/node"
if [ ! -x "$node_bin" ]; then
  if command -v node >/dev/null && [ "$(node -p 'process.versions.node')" = "$version" ]; then
    node_bin="$(command -v node)"
  else
    [ "$command" = bootstrap ] || [ "$command" = ci-plan ] || { echo 'Pinned Node missing. Run scripts/mobile.sh bootstrap.' >&2; exit 1; }
    [ "$(uname -m)" = x86_64 ] || { echo 'Only x86_64 Linux is pinned.' >&2; exit 1; }
    mkdir -p "$tools/downloads" "$tools/node/$version"
    archive="$tools/downloads/node-bootstrap.tar.gz"
    curl --fail --location --retry 2 "$url" --output "$archive"
    printf '%s  %s\n' "$checksum" "$archive" | sha256sum --check -
    tar -xzf "$archive" -C "$tools/node/$version" --strip-components=1
  fi
fi
[ "$("$node_bin" -p 'process.versions.node')" = "$version" ] || exit 1
exec "$node_bin" "$root/scripts/mobile.mjs" "$command" "$@"
